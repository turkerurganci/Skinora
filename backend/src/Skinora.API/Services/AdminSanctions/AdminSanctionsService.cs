using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Orders;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Models;
using Skinora.Shared.Persistence;
using Skinora.Shared.Sanctions;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.AdminSanctions;

/// <inheritdoc cref="IAdminSanctionsService"/>
public sealed class AdminSanctionsService : IAdminSanctionsService
{
    private const int MaxPageSize = 100;
    private const int DefaultPageSize = 20;

    private readonly AppDbContext _db;
    private readonly IAuditLogger _audit;
    private readonly IWalletAddressValidator _addressValidator;
    private readonly ISanctionsViolationHandler _violations;
    private readonly TimeProvider _clock;
    private readonly ILogger<AdminSanctionsService> _logger;
    private readonly IRestrictedOrders? _marketOrders;

    public AdminSanctionsService(
        AppDbContext db,
        IAuditLogger audit,
        IWalletAddressValidator addressValidator,
        ISanctionsViolationHandler violations,
        TimeProvider clock,
        ILogger<AdminSanctionsService> logger,
        IRestrictedOrders? marketOrders = null)
    {
        _db = db;
        _audit = audit;
        _addressValidator = addressValidator;
        _violations = violations;
        _clock = clock;
        _logger = logger;
        _marketOrders = marketOrders;
    }

    public async Task<PagedResult<SanctionedAddressDto>> ListAsync(
        AdminSanctionsListQuery query, CancellationToken cancellationToken)
    {
        var isActive = query.IsActive ?? true;

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize switch
        {
            <= 0 => DefaultPageSize,
            > MaxPageSize => MaxPageSize,
            _ => query.PageSize,
        };

        // 07 §9.23 — `network` filtresi BlockchainNetwork adıdır (T145);
        // verilmezse TRON. Tanınmayan bir değer (ör. T145 öncesinin 'TRC-20')
        // hiçbir satırla eşleşmez — eski davranışla aynı: bilinmeyen filtre
        // boş sayfa döner, 400 değil.
        if (!string.IsNullOrWhiteSpace(query.Network)
            && !SanctionedAddressNetworks.TryParse(query.Network, out _))
        {
            return new PagedResult<SanctionedAddressDto>
            {
                Items = [],
                Page = page,
                PageSize = pageSize,
                TotalCount = 0,
            };
        }

        var network = string.IsNullOrWhiteSpace(query.Network)
            ? BlockchainNetwork.TRON
            : Enum.Parse<BlockchainNetwork>(query.Network);

        var q = _db.Set<SanctionedAddress>()
            .AsNoTracking()
            .Where(s => s.Network == network && s.IsActive == isActive);

        if (!string.IsNullOrWhiteSpace(query.Source)
            && SanctionedAddressSources.IsKnown(query.Source))
        {
            q = q.Where(s => s.Source == query.Source);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            var pattern = $"%{SqlLikeEscaper.Escape(search)}%";
            q = q.Where(s => EF.Functions.Like(s.Address, pattern));
        }

        var sortBy = (query.SortBy ?? "listedAt").Trim().ToLowerInvariant();
        var desc = !string.Equals(query.SortOrder, "asc", StringComparison.OrdinalIgnoreCase);

        q = (sortBy, desc) switch
        {
            ("address", true) => q.OrderByDescending(s => s.Address),
            ("address", false) => q.OrderBy(s => s.Address),
            (_, false) => q.OrderBy(s => s.ListedAt),
            _ => q.OrderByDescending(s => s.ListedAt),
        };

        var total = await q.CountAsync(cancellationToken);

        var rows = await q
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var adminIds = rows
            .Where(r => r.AddedByAdminId.HasValue)
            .Select(r => r.AddedByAdminId!.Value)
            .Distinct()
            .ToArray();

        var admins = adminIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await _db.Set<User>()
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(u => adminIds.Contains(u.Id))
                .Select(u => new { u.Id, Name = u.SteamDisplayName })
                .ToDictionaryAsync(x => x.Id, x => string.IsNullOrEmpty(x.Name) ? "—" : x.Name, cancellationToken);

        var items = rows
            .Select(r => MapDto(r, admins))
            .ToList();

        return new PagedResult<SanctionedAddressDto>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = total,
        };
    }

    public async Task<AddSanctionedAddressOutcome> AddAsync(
        Guid adminId,
        AddSanctionedAddressRequest request,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        var rawAddress = request.Address?.Trim();
        if (string.IsNullOrWhiteSpace(rawAddress))
            return Fail(AddSanctionedAddressStatus.ValidationFailed, "address is required.");

        // 07 §9.24 (T145) — network is a BlockchainNetwork name; omitted means
        // TRON (pre-F8 behaviour). The validator is chosen by network.
        var networkValue = string.IsNullOrWhiteSpace(request.Network)
            ? nameof(BlockchainNetwork.TRON)
            : request.Network.Trim();
        if (!SanctionedAddressNetworks.TryParse(networkValue, out var network))
            return Fail(AddSanctionedAddressStatus.ValidationFailed,
                $"network must be one of: {string.Join(", ", SanctionedAddressNetworks.All)}.");

        // Validator by network (T146 — the same one the profile write path uses).
        // TRON: base58check with the real checksum. Ethereum: a mixed-case
        // address must carry a valid EIP-55 checksum; an all-lowercase /
        // all-uppercase address has no checksum to verify and is accepted — the
        // list is curated by an admin copying from the source feed, and the
        // stored form is lowercase either way (06 §1.4).
        var validation = _addressValidator.Validate(network, rawAddress);
        if (!validation.IsUsable)
            return Fail(AddSanctionedAddressStatus.InvalidAddress,
                network == BlockchainNetwork.TRON
                    ? "Wallet address is not a valid Tron (TRC-20) address (base58check)."
                    : "Wallet address is not a valid Ethereum address (0x + 40 hex, EIP-55 checksum when mixed case).");

        // Canonical form (06 §1.4): what is stored, compared and echoed back.
        var address = BlockchainAddress.Canonicalize(rawAddress);

        var source = (request.Source ?? SanctionedAddressSources.Manual).Trim();
        if (!SanctionedAddressSources.IsKnown(source))
            return Fail(AddSanctionedAddressStatus.ValidationFailed,
                $"source must be one of: {string.Join(", ", SanctionedAddressSources.All)}.");

        var reason = request.Reason?.Trim();
        if (reason is { Length: > 500 })
            return Fail(AddSanctionedAddressStatus.ValidationFailed,
                "reason must not exceed 500 characters.");

        // 06 §3.25 filtered UQ — ağ başına aktif satır başına benzersiz adres.
        // Defansif pre-insert kontrolü: race ihtimaline karşı DB constraint
        // son hat olarak kalır; concurrent insert UQ ihlali ile düşer (catch).
        if (await FindActiveListingAsync(network, address, cancellationToken) is { } listed)
            return await RescanListedAsync(network, listed);

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var entity = new SanctionedAddress
        {
            Id = Guid.NewGuid(),
            Address = address,
            Network = network,
            Source = source,
            Reason = reason,
            ListedAt = nowUtc,
            AddedByAdminId = adminId,
            IsActive = true,
            // T172m — 07 §9.24 "ListedAt = CreatedAt"; before T172m nothing
            // wrote these columns and the row answered 0001-01-01.
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
        };

        _db.Set<SanctionedAddress>().Add(entity);

        await _audit.LogAsync(new AuditLogEntry(
            UserId: null,
            ActorId: adminId,
            ActorType: ActorType.ADMIN,
            Action: AuditAction.SANCTIONS_LIST_ADDRESS_ADDED,
            EntityType: nameof(SanctionedAddress),
            EntityId: entity.Id.ToString(),
            OldValue: null,
            NewValue: JsonSerializer.Serialize(new
            {
                address = entity.Address,
                network = entity.Network.ToString(),
                source = entity.Source,
                reason = entity.Reason,
            }),
            IpAddress: ipAddress), cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Concurrent admin AD23 — UQ_SanctionedAddresses_Network_Address_Active
            // tetiklendi. Diğer admin'in girdiği satır aktifse 409 döndür;
            // değilse rethrow (await catch filter'ında yasak, bu yüzden
            // body içinde check yapılır).
            if (await FindActiveListingAsync(network, address, cancellationToken) is { } winner)
            {
                // The refused insert is still tracked; the scan's saves must not repeat it.
                _db.ChangeTracker.Clear();
                return await RescanListedAsync(network, winner);
            }

            throw;
        }

        // 06 §3.25 retroaktif eşleşme: yeni adres mevcut kullanıcıların aynı
        // ağdaki ödeme ya da iade adresiyle (UserWalletAddress, T146) eşleşirse
        // fraud flag + emergency hold cascade tetikle (07 §9.24 "Yan etkiler").
        await ScanOwnersAsync(network, new ActiveListing(address, source, entity.ListedAt, entity.CreatedAt));

        var dto = MapDto(entity, new Dictionary<Guid, string>());
        if (entity.AddedByAdminId.HasValue)
        {
            var adminName = await _db.Set<User>()
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(u => u.Id == entity.AddedByAdminId.Value)
                .Select(u => u.SteamDisplayName)
                .FirstOrDefaultAsync(cancellationToken);
            dto = dto with
            {
                AddedBy = new SanctionedAddressAdminDto(
                    entity.AddedByAdminId.Value,
                    string.IsNullOrEmpty(adminName) ? "—" : adminName),
            };
        }

        return new AddSanctionedAddressOutcome(
            AddSanctionedAddressStatus.Added, dto, null);
    }

    public async Task<DeactivateSanctionedAddressOutcome> DeactivateAsync(
        Guid adminId,
        Guid sanctionedAddressId,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        var row = await _db.Set<SanctionedAddress>()
            .FirstOrDefaultAsync(s => s.Id == sanctionedAddressId, cancellationToken);

        if (row is null)
            return new DeactivateSanctionedAddressOutcome(
                DeactivateSanctionedAddressStatus.NotFound, null,
                $"Sanctioned address '{sanctionedAddressId}' was not found.");

        if (!row.IsActive)
            return new DeactivateSanctionedAddressOutcome(
                DeactivateSanctionedAddressStatus.AlreadyInactive, null,
                "Sanctioned address is already inactive.");

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        row.IsActive = false;
        row.UpdatedAt = nowUtc; // 07 §9.25 — the deactivation is the update (T172m)

        await _audit.LogAsync(new AuditLogEntry(
            UserId: null,
            ActorId: adminId,
            ActorType: ActorType.ADMIN,
            Action: AuditAction.SANCTIONS_LIST_ADDRESS_REMOVED,
            EntityType: nameof(SanctionedAddress),
            EntityId: row.Id.ToString(),
            OldValue: null,
            NewValue: JsonSerializer.Serialize(new
            {
                address = row.Address,
                network = row.Network.ToString(),
                source = row.Source,
            }),
            IpAddress: ipAddress), cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        return new DeactivateSanctionedAddressOutcome(
            DeactivateSanctionedAddressStatus.Deactivated,
            new DeactivateSanctionedAddressResponse(
                row.Id, row.Address, false, nowUtc),
            null);
    }

    /// <summary>
    /// T177 — AD23 for an address that is already listed answers 409, but runs the
    /// scan again first: that is how an admin finishes a scan that failed for some
    /// owners. The stored row is scanned, not the typed address: the index ignores
    /// letter case, a TRON address does not.
    /// </summary>
    private async Task<AddSanctionedAddressOutcome> RescanListedAsync(
        BlockchainNetwork network, ActiveListing listed)
    {
        await ScanOwnersAsync(network, listed);
        return Fail(AddSanctionedAddressStatus.AlreadyListed,
            "Address is already on the active sanctions list.");
    }

    /// <summary>
    /// Flags every owner of a listed address and freezes their active
    /// transactions (06 §3.25, 05 §12.6). Repeatable: an owner who is already
    /// flagged and frozen gets no new record.
    /// </summary>
    /// <remarks>
    /// The address is on the list by now, so the scan does not stop halfway: not
    /// when the request is cancelled, and not when one owner fails. The others
    /// are still done, then the request fails so that the admin repeats it.
    /// </remarks>
    private async Task ScanOwnersAsync(BlockchainNetwork network, ActiveListing listed)
    {
        var (address, source) = (listed.Address, listed.Source);
        var scanToken = CancellationToken.None;
        var candidates = await _db.Set<UserWalletAddress>()
            .AsNoTracking()
            .Where(w => w.Network == network && w.Address == address)
            .Select(w => new { w.UserId, w.Address })
            .ToListAsync(scanToken);

        // T194 (05 §12.2 row 11, ⚠ GÜVENLİK) — a marketplace order keeps the address it was
        // given, also once it has closed: whoever closes it, this scan or a later one must still
        // find its owner. Before the transactions: an order that is approved in this moment is
        // seen here as an order, or below as the transaction it has become.
        IEnumerable<Guid> orderOwnerIds = _marketOrders is null
            ? []
            : await _marketOrders.FindAddressOwnersAsync(network, address, listed.Since, scanToken);
        // A transaction keeps the address it was given even after the user
        // changes their profile, so the pinned ones are read too.
        var pinnedOwnerIds = await FindPinnedOwnersAsync(network, address, scanToken);

        // Son karar kanonik biçimin birebir karşılaştırmasıdır — DB collation'ı
        // büyük/küçük harfe duyarsız olsa da TRON base58 duyarlı kalır.
        var affectedUserIds = candidates
            .Where(w => string.Equals(w.Address, address, StringComparison.Ordinal))
            .Select(w => w.UserId)
            .Union(pinnedOwnerIds)
            .Union(orderOwnerIds)
            .ToList();

        var failed = 0;
        foreach (var userId in affectedUserIds)
        {
            try
            {
                await _violations.RecordRetroactiveMatchAsync(userId, address, source, scanToken);
            }
            catch (Exception ex)
            {
                failed++;
                // What this owner left unsaved must not go out with the next one's save.
                _db.ChangeTracker.Clear();
                _logger.LogError(ex,
                    "SANCTIONS SCAN — user {UserId} could not be flagged and frozen ({Network}); the scan goes on.",
                    userId, network);
            }
        }

        // After the owners, whatever became of them: the address alone is reason enough.
        var ordersLeft = false;
        try
        {
            if (_marketOrders is not null) await _marketOrders.CloseForAddressAsync(network, address, scanToken);
        }
        catch (Exception ex)
        {
            ordersLeft = true;
            _db.ChangeTracker.Clear();
            _logger.LogError(
                "SANCTIONS SCAN — waiting marketplace orders with the listed {Network} address could not be closed: {ErrorType}.",
                network, ex.GetType().Name);
        }

        if (failed == 0 && !ordersLeft) return;
        if (failed == 0)
            throw new InvalidOperationException(
                "The address is listed, but not every waiting marketplace order with it could be closed. Repeat the request to finish the scan.");

        _logger.LogError(
            "SANCTIONS SCAN INCOMPLETE — {Failed} of {Total} owners of a listed {Network} address could not be processed; repeat the AD23 request to finish the scan.",
            failed, affectedUserIds.Count, network);
        throw new InvalidOperationException(
            $"The address is listed, but {failed} of {affectedUserIds.Count} owners could not be processed. Repeat the request to finish the scan.");
    }

    /// <summary>
    /// Whose address <paramref name="address"/> is in an unfinished transaction:
    /// the seller for the payout address, the buyer for the refund address. Until
    /// the buyer accepts, the seller's addresses are on the network options
    /// (06 §3.5b). Compared letter for letter, like the profile addresses.
    /// </summary>
    private async Task<IReadOnlyCollection<Guid>> FindPinnedOwnersAsync(
        BlockchainNetwork network, string address, CancellationToken cancellationToken)
    {
        var pinned = await _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.Network == network
                && !TransactionStatusSets.Terminal.Contains(t.Status)
                && (t.SellerPayoutAddress == address || t.BuyerRefundAddress == address))
            .Select(t => new { t.SellerId, t.SellerPayoutAddress, t.BuyerId, t.BuyerRefundAddress })
            .ToListAsync(cancellationToken);
        var offered = await _db.Set<TransactionNetworkOption>()
            .AsNoTracking()
            .Where(o => o.Network == network
                && o.SellerPayoutAddress == address
                && !TransactionStatusSets.Terminal.Contains(o.Transaction.Status))
            .Select(o => new { o.Transaction.SellerId, o.SellerPayoutAddress })
            .ToListAsync(cancellationToken);

        bool Same(string? candidate) => string.Equals(candidate, address, StringComparison.Ordinal);

        var owners = new HashSet<Guid>();
        foreach (var t in pinned)
        {
            if (Same(t.SellerPayoutAddress)) owners.Add(t.SellerId);
            if (Same(t.BuyerRefundAddress) && t.BuyerId is { } buyerId) owners.Add(buyerId);
        }
        foreach (var o in offered)
        {
            if (Same(o.SellerPayoutAddress)) owners.Add(o.SellerId);
        }
        return owners;
    }

    // `address` is canonical. The UQ is evaluated by the database collation,
    // so the pre-check asks the same question the index does.
    private async Task<ActiveListing?> FindActiveListingAsync(
        BlockchainNetwork network, string address, CancellationToken cancellationToken)
        => await _db.Set<SanctionedAddress>()
            .AsNoTracking()
            .Where(s => s.IsActive && s.Network == network && s.Address == address)
            .Select(s => new ActiveListing(s.Address, s.Source, s.ListedAt, s.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    /// <param name="ListedAt">A source's own date may lie years before the row (06 §3.25).</param>
    /// <param name="CreatedAt">Empty (0001-01-01) in rows written before T172m.</param>
    private sealed record ActiveListing(string Address, string Source, DateTime ListedAt, DateTime CreatedAt)
    {
        /// <summary>
        /// When this row came into force. An address taken off the list and put on it again has a
        /// new row, so the time before it is never counted in.
        /// </summary>
        public DateTime Since => CreatedAt > ListedAt ? CreatedAt : ListedAt;
    }

    private static AddSanctionedAddressOutcome Fail(
        AddSanctionedAddressStatus status, string message)
        => new(status, null, message);

    private static SanctionedAddressDto MapDto(
        SanctionedAddress row, IReadOnlyDictionary<Guid, string> admins)
    {
        SanctionedAddressAdminDto? addedBy = null;
        if (row.AddedByAdminId.HasValue
            && admins.TryGetValue(row.AddedByAdminId.Value, out var name))
        {
            addedBy = new SanctionedAddressAdminDto(row.AddedByAdminId.Value, name);
        }

        return new SanctionedAddressDto(
            Id: row.Id,
            Address: row.Address,
            Network: row.Network.ToString(),
            Source: row.Source,
            Reason: row.Reason,
            ListedAt: row.ListedAt,
            AddedBy: addedBy,
            IsActive: row.IsActive,
            CreatedAt: KnownOrNull(row.CreatedAt),
            UpdatedAt: KnownOrNull(row.UpdatedAt));
    }

    /// <summary>
    /// T172m — a row saved before T172m carries <c>0001-01-01</c> (nothing wrote
    /// the column). That is "unknown", not a date: answered as <c>null</c> and
    /// never back-filled with a made-up value.
    /// </summary>
    internal static DateTime? KnownOrNull(DateTime value)
    {
        return value == default ? null : value;
    }
}
