import sql from 'mssql';
import { expireFakeProtection, setFakeInventory } from './api';
import { e2eConfig } from './config';

let pool: sql.ConnectionPool | null = null;

async function getPool(): Promise<sql.ConnectionPool> {
  if (pool && pool.connected) return pool;
  pool = await new sql.ConnectionPool({
    server: e2eConfig.db.server,
    port: e2eConfig.db.port,
    user: e2eConfig.db.user,
    password: e2eConfig.db.password,
    database: e2eConfig.db.database,
    options: { encrypt: false, trustServerCertificate: true },
    pool: { max: 4, min: 0, idleTimeoutMillis: 30_000 },
  }).connect();
  return pool;
}

// Fixed seed identities — the e2e stack runs against a fresh DB, so these never
// collide. Two real TRON addresses — since T146 the backend checks the
// base58check checksum and the 0x41 version byte, not only the shape
// (tronweb `isAddress` = true for both).
export const seed = {
  sellerId: '11111111-1111-1111-1111-111111111111',
  sellerSteamId: '76561198000000060',
  sellerPayoutAddress: 'TKzxdSv2FZKQrEqkKVgp5DcwEXBEKMg2Ax',
  buyerId: '22222222-2222-2222-2222-222222222222',
  buyerSteamId: '76561198000000061',
  buyerRefundAddress: 'TVjCCQghBmKJK4ZGa26fpJYxTxvZzzAK1W',
  // T119a — POST /accept requires a Steam trade URL whose `partner` resolves to
  // the accepting buyer's own SteamID64 (partner = SteamID64 - 76561197960265728).
  // 76561198000000061 - 76561197960265728 = 39734333.
  buyerTradeUrl: 'https://steamcommunity.com/tradeoffer/new/?partner=39734333&token=E2ETOKEN',
  priceCacheId: '44444444-4444-4444-4444-444444444444',
  // Admin actor for the admin-cancel scenarios (T108). AuditLog.ActorId is an
  // FK to Users, so the admin must exist as a row, and since T227 the backend
  // reads the admin's role from the database on every request: a super_admin
  // claim alone is refused. ensureAdmin() writes the user, the role and the
  // assignment.
  adminId: '55555555-5555-5555-5555-555555555555',
  adminRoleId: '55555555-5555-5555-5555-555555555556',
  adminUserRoleId: '55555555-5555-5555-5555-555555555557',
  adminSteamId: '76561198000000099',
  // Fixed id for the account-level FraudFlag the T111 fund-flow-block scenario
  // inserts for the seller (so the test can reject it by id to unblock).
  accountFlagId: '66666666-6666-6666-6666-666666666666',
  // The listed item. These two constants DRIVE the seed rather than mirror a
  // fixture: seedHappyPath() writes them into the seller's fake inventory and
  // the ItemPriceCaches row below is keyed by the same market hash name. T137
  // retired the fake's constant inventory — an undriven steamId now reads
  // EMPTY, so there is no default item left to 'match'; the fake's
  // AK47_REDLINE catalog template supplies the remaining fields (class,
  // instance, type, exterior, tradable/marketable).
  itemAssetId: '11111111001',
  itemMarketHashName: 'AK-47 | Redline (Field-Tested)',
  price: '100.00',
  // T138 — a SECOND listable item, seeded into the same seller inventory with
  // its own ItemPriceCaches row at the same price (so it is as deviation-free as
  // the first). It exists because T128 added a (SellerId, ItemAssetId)
  // uniqueness gate over active transactions: any scenario that needs a seller
  // to hold TWO transactions open at once — the 03 §7.2 high-volume rule is the
  // one in tree — is rejected ITEM_ALREADY_LISTED on the second create unless it
  // lists a different asset. Matches the fake's AWP_ASIIMOV catalog template.
  secondItemAssetId: '11111111002',
  secondItemMarketHashName: 'AWP | Asiimov (Field-Tested)',
  secondPriceCacheId: '44444444-4444-4444-4444-444444444445',
  // T138 — a Steam identity that is NEITHER party. Used by the misdelivery
  // scenario (02 §9.2 / §10.1): the seller trades the item to this id, so the
  // asset leaves the seller's inventory while the buyer's class count never
  // rises — the exact pair of readings that raises MisdeliverySignature. Nothing
  // seeds it in the DB; it only ever has to exist on the fake.
  outsiderSteamId: '76561198000000077',
  // T155 — the parties' Ethereum addresses (11 §F8 K3/K9). Two of the EIP-55
  // specification's own examples (eips.ethereum.org/EIPS/eip-55), so the
  // checksum is valid by an independent source and the backend accepts them
  // without the lower-case confirmation step (T146 ii). Stored lower-case
  // (06 §1.4), which is what the DB-side assertions compare against.
  sellerEthereumPayoutAddress: '0xfB6916095ca1df60bB79Ce92cE3Ea74c37c5d359',
  buyerEthereumRefundAddress: '0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed',
  // The e2e stack's Ethereum hot wallet (docker-compose.e2e.yml
  // ETHEREUM_HOT_WALLET_ADDRESS) — where an Ethereum deposit is swept to.
  ethereumHotWallet: '0xe2e0000000000000000000000000000000000002',
  tronHotWallet: 'TE2eHotWa11etFakeAddress2222222222',
};

// The buyer's on-chain wallet the fake sidecar pays FROM = fakeTronAddress(999_001)
// (sidecar-fake/src/routes/control.ts BUYER_WALLET). Since T147 (11 §F8 K9) no
// refund goes back here: every refund — the payment-edge-case rejections and the
// item-timeout BUYER_REFUND alike — goes to seed.buyerRefundAddress, the refund
// address fixed at acceptance. Kept so the specs can assert the refund is NOT
// sent to the payment source.
export const fakeBuyerWallet = 'TGDcTRVZVvKBUE7h5fRCVUjRGj6K52AFWg';

// T155 — the Ethereum wallet the fake pays FROM on an Ethereum deposit
// (sidecar-fake networks.ts ETHEREUM.buyerWallet = fakeEthereumAddress(999_001),
// lower-cased). Same role as fakeBuyerWallet: K9 says no refund may go here.
export const fakeEthereumBuyerWallet = '0xa5dfaa6e093408af19263350166f2a30ccda6d48';

/** Seed seller, buyer, and a matching price-cache row (0% deviation → CREATED,
 *  not FLAGGED). Idempotent: clears prior e2e rows first.
 *
 *  T137a — no bot row is seeded any more. T117's P2P pivot dropped
 *  PlatformSteamBots, TradeOffers and BotRecoveryItems (migration
 *  20260809162642_T117_P2P_Pivot), so the platform never holds the item and
 *  there is no escrow slot to reserve: the seller sends the item directly to
 *  the buyer (02 §2.1).
 *
 *  The buyer is a pre-registered STEAM_ID user seeded up-front, so create sets
 *  the transaction's BuyerId — the mainline shape exercised by both the API and
 *  UI smokes. Post-WP20 the detail service's canAccept gate
 *  (`role==buyer && CREATED`) enables the accept form for a registered STEAM_ID
 *  buyer, not only a BuyerId-null prospect. */
export async function seedHappyPath(): Promise<typeof seed> {
  const p = await getPool();
  const r = () => p.request();

  // Cleanup (best-effort, FK-safe) so a re-run on a non-fresh DB is clean.
  //
  // Drain un-PROCESSED OutboxMessages FIRST. The previous test's transactions are
  // about to be deleted below; any still-PENDING/FAILED outbox row that, on
  // dispatch, inserts a Notification referencing one of those (now-gone)
  // transactions trips FK_Notifications_Transactions_TransactionId. Because the
  // dispatcher batches rows into one SaveChanges, that single FK failure rolls
  // back the whole batch and the row is retried forever — permanently blocking
  // every later notification (e.g. a subsequent suite's EMERGENCY_HOLD_APPLIED)
  // from committing. Deleting Notifications without draining the outbox that
  // re-creates them left this gap; clearing both closes it (the e2e backend has
  // no other producer, so a global non-PROCESSED purge is safe between tests).
  //
  // T137a — two corrections to this batch:
  //
  // 1. Table set. Every child with a NO-ACTION TransactionId FK must be purged
  //    before Transactions. TradeOffers and PlatformSteamBots left the model
  //    (T117 dropped them); DeliveryEvidenceCaptures (T125), Disputes and
  //    SellerPayoutIssues joined it after this batch was written;
  //    PartnerInventoryObservations (T172g) too — without it the Transactions
  //    delete fails and the next test trips PK_Users.
  // 2. Silence. SQL Server resolves object names for an ad-hoc batch at COMPILE
  //    time, so ONE unknown table turns the whole purge into a no-op — no
  //    statement runs at all. That is how the retired-table references survived
  //    four tasks: the cleanup silently stopped deleting anything while
  //    `.catch(() => undefined)` kept the harness quiet, and the only visible
  //    symptom was a duplicate-key error two tests later. The failure is logged
  //    now; it stays non-fatal (a fresh DB has nothing to clean).
  await r()
    .input('s', sql.UniqueIdentifier, seed.sellerId)
    .input('b', sql.UniqueIdentifier, seed.buyerId)
    .input('item', sql.NVarChar(200), seed.itemMarketHashName)
    .input('item2', sql.NVarChar(200), seed.secondItemMarketHashName)
    .batch(
      `DELETE FROM OutboxMessages WHERE Status <> 'PROCESSED';
       DELETE FROM Notifications WHERE UserId IN (@s,@b);
       DELETE FROM FraudFlags WHERE UserId IN (@s,@b);
       DELETE FROM AuditLogs WHERE UserId IN (@s,@b) OR ActorId IN (@s,@b);
       DELETE evc FROM DeliveryEvidenceCaptures evc JOIN Transactions t ON evc.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE pio FROM PartnerInventoryObservations pio JOIN Transactions t ON pio.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE d FROM Disputes d JOIN Transactions t ON d.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE spi FROM SellerPayoutIssues spi JOIN Transactions t ON spi.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE bt FROM BlockchainTransactions bt JOIN Transactions t ON bt.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE pa FROM PaymentAddresses pa JOIN Transactions t ON pa.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE o FROM TransactionNetworkOptions o JOIN Transactions t ON o.TransactionId=t.Id WHERE t.SellerId=@s;
       DELETE FROM TransactionHistory WHERE TransactionId IN (SELECT Id FROM Transactions WHERE SellerId=@s);
       DELETE FROM Transactions WHERE SellerId=@s;
       DELETE FROM AdminUserRoles WHERE UserId IN (@s,@b);
       DELETE FROM UserWalletAddresses WHERE UserId IN (@s,@b);
       DELETE FROM Users WHERE Id IN (@s,@b);
       DELETE FROM ItemPriceCaches WHERE MarketHashName IN (@item,@item2);`,
    )
    .catch((err: unknown) => {
      console.warn(`[e2e:db] seed cleanup batch failed — stale rows may remain: ${String(err)}`);
    });

  // T169 — the payout/refund launch gate (`outbound.auto_send_enabled`) is
  // seeded CLOSED: every SELLER_PAYOUT / *_REFUND row waits for an admin
  // approval (AD41). The suites measure the money pipeline itself (refund
  // CONFIRMED, payout → COMPLETED), not the approval step, so the harness opens
  // the gate the way an admin would — the row is not env-bootstrappable on
  // purpose. The approval path has its own backend tests (OutboundApprovalTests).
  await r().query(
    `UPDATE SystemSettings SET Value = 'true', IsConfigured = 1, UpdatedAt = SYSUTCDATETIME()
     WHERE [Key] = 'outbound.auto_send_enabled'`,
  );

  // T172g — the trace settlement (02 §4.5.1) needs TWO context-2 sightings at
  // least `settlement.unprotected_second_sighting_minutes` apart (seeded 10),
  // and outside the fast window (T172r: 10 min before PayoutEligibleAt to 2 h
  // after it) re-reads a row only every `settlement.trace_read_interval_minutes`
  // (seeded 15). Both are admin-tunable and read straight from the table on
  // every job tick (no cache), so the harness shortens them to 1 minute the way
  // it opens the payout gate above. This shortens only the WAITING: the job
  // still reads the buyer's partner inventory for real, twice, and decides
  // from what it sees. The cron (every 10 seconds) and the fast window's
  // 20-second pace are consts and are not touched: a verdict costs the gap plus
  // a read or two, ~1.5 minutes of real time.
  await r().query(
    `UPDATE SystemSettings SET Value = '1', IsConfigured = 1, UpdatedAt = SYSUTCDATETIME()
     WHERE [Key] IN ('settlement.unprotected_second_sighting_minutes',
                     'settlement.trace_read_interval_minutes')`,
  );

  // T169a — the deposit refund daily limit (100 USDT per network in any 24 h)
  // would hold refunds once the suites' refunds of one run add up; the suites
  // measure the refund pipeline, not the limit (DepositRefundDailyLimitTests
  // own that), so the harness lifts it the way an admin would.
  await r().query(
    `UPDATE SystemSettings SET Value = '1000000', IsConfigured = 1, UpdatedAt = SYSUTCDATETIME()
     WHERE [Key] IN ('blockchain.tron.deposit_refund_daily_limit_usdt',
                     'blockchain.ethereum.deposit_refund_daily_limit_usdt')`,
  );

  // Seller — MA verified + payout address + backdated account (dodges new-account limit).
  //
  // T166 — every seeded party carries the ToS + 18+ stamps (TosAccepted*,
  // AgeConfirmedAt). The backend now enforces them server-side: an account
  // without them gets 403 TOS_NOT_ACCEPTED on every gated endpoint, exactly
  // as a real user who closed the callback modal would.
  //
  // 08 §2.2a — `SteamAccountCreatedAt` DOLU seed edilir ve bilerek çok eskidir.
  // Bu kolonu üretimde Steam girişi yazar (`GetPlayerSummaries.timecreated`);
  // e2e kullanıcıları DB'ye doğrudan ekleniyor, yani o yol hiç koşmuyor. NULL
  // bırakılırsa işlem kapıları koşulu ÖLÇEMEZ ve fail-closed davranır — her
  // senaryo `STEAM_UNAVAILABLE` ile create adımında durur. Tarih Steam'in
  // 15 günlük takas beklemesinin çok ötesinde seçildi ki süitler o eşiği
  // kazara ölçmesin; eşiğin kendisi birim testlerde pinli.
  //
  // T146 — the payout address is a per-network row (UserWalletAddresses,
  // 06 §1.4), not a Users column. ChangedAt stays NULL: an address with no
  // change time carries no payout cooldown, as the old NULL column did.
  await r()
    .input('id', sql.UniqueIdentifier, seed.sellerId)
    .input('steamId', sql.NVarChar(20), seed.sellerSteamId)
    .input('name', sql.NVarChar(100), 'E2E Seller')
    .input('payout', sql.NVarChar(50), seed.sellerPayoutAddress)
    .query(
      `INSERT INTO Users (Id, SteamId, SteamDisplayName, PreferredLanguage,
         MobileAuthenticatorVerified, SteamAccountCreatedAt,
         CompletedTransactionCount, IsDeactivated, IsSuspended, IsDeleted,
         TosAcceptedVersion, TosAcceptedAt, AgeConfirmedAt,
         CreatedAt, UpdatedAt)
       VALUES (@id, @steamId, @name, 'en', 1, DATEADD(DAY,-400,SYSUTCDATETIME()), 0, 0, 0, 0,
         '1.0', DATEADD(DAY,-60,SYSUTCDATETIME()), DATEADD(DAY,-60,SYSUTCDATETIME()),
         DATEADD(DAY,-60,SYSUTCDATETIME()), SYSUTCDATETIME());
       INSERT INTO UserWalletAddresses (Id, UserId, Network, Type, Address, ChangedAt, CreatedAt, UpdatedAt)
       VALUES (NEWID(), @id, 'TRON', 'PAYOUT', @payout, NULL, SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );

  // Buyer — registered STEAM_ID user, seeded up-front so create sets BuyerId.
  await insertBuyer();

  // Price cache — fresh row equal to the listing price ⇒ 0% deviation ⇒ no flag,
  // independent of Steam Market reachability. Written for BOTH seeded items
  // (T138): a create against the second asset with no cache row would deviate
  // against whatever the live provider answers, which in the e2e stack is
  // nothing — the point of the row is that the outcome does not depend on that.
  await insertPriceCache(seed.priceCacheId, seed.itemMarketHashName);
  await insertPriceCache(seed.secondPriceCacheId, seed.secondItemMarketHashName);

  // Fake Steam side — the SELLER holds the listed item (T137 fix round, B1).
  // T137 made an undriven steamId read PUBLIC + EMPTY, so create's Stage 5
  // seller-inventory check rejected every scenario with ITEM_NOT_IN_INVENTORY:
  // no spec or harness ever drove the fake. Seeding it here — the one function
  // all ten specs call, and which runs AFTER their beforeEach
  // resetFakeSteamState() — restores create suite-wide without touching a
  // single scenario (the P2P rewrite stays T138's scope).
  //
  // ONLY the seller is seeded. The buyer's ZERO baseline is what the delivery
  // check counts its class delta against (06 §3.5) and is the whole point of
  // the empty default — handing the buyer a copy would destroy it.
  //
  // Loud on failure: a silent no-op here is exactly the T137a failure mode (a
  // setup step that quietly stopped working and surfaced two tests later).
  const inventory = await setFakeInventory(seed.sellerSteamId, {
    items: [
      {
        catalog: 'AK47_REDLINE',
        assetId: seed.itemAssetId,
        name: seed.itemMarketHashName,
        marketHashName: seed.itemMarketHashName,
      },
      // T138 — the second listable item (see seed.secondItemAssetId). Seeded
      // unconditionally rather than by the one suite that needs it: the seller
      // simply owns two skins, which is the ordinary case, and a scenario that
      // ignores it is unaffected (create names one assetId, and the delivery
      // baseline counts ONE class).
      {
        catalog: 'AWP_ASIIMOV',
        assetId: seed.secondItemAssetId,
        name: seed.secondItemMarketHashName,
        marketHashName: seed.secondItemMarketHashName,
      },
    ],
  });
  if (!inventory.ok) {
    throw new Error(
      `[e2e:db] seeding the seller's fake inventory failed (${inventory.status}): ` +
        JSON.stringify(inventory.body),
    );
  }

  return seed;
}

/** T155 — give the seeded SELLER an Ethereum payout address next to the TRON
 *  one, so a listing may accept both networks (07 §7.2: only networks with a
 *  registered payout address). Call after seedHappyPath, which clears the
 *  parties' UserWalletAddresses rows. Lower-case, as the backend stores EVM
 *  addresses (06 §1.4); ChangedAt NULL = no payout cooldown, like the TRON row. */
export async function seedEthereumPayoutAddress(): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, seed.sellerId)
    .input('payout', sql.NVarChar(50), seed.sellerEthereumPayoutAddress.toLowerCase())
    .query(
      `INSERT INTO UserWalletAddresses (Id, UserId, Network, Type, Address, ChangedAt, CreatedAt, UpdatedAt)
       VALUES (NEWID(), @id, 'ETHEREUM', 'PAYOUT', @payout, NULL, SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );
}

export interface DepositRow {
  address: string;
  network: string;
  expectedAmount: number;
  hdWalletIndex: number;
}

/** The transaction's deposit PaymentAddress (06 §3.7), or null before one is allocated. */
export async function getDeposit(transactionId: string): Promise<DepositRow | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 Address, Network, ExpectedAmount, HdWalletIndex FROM PaymentAddresses
       WHERE TransactionId = @tx AND IsDeleted = 0 ORDER BY CreatedAt DESC`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    address: String(row.Address),
    network: String(row.Network),
    expectedAmount: Number(row.ExpectedAmount),
    hdWalletIndex: Number(row.HdWalletIndex),
  };
}

export interface ChainRow {
  id: string;
  type: string;
  status: string;
  network: string;
  toAddress: string;
  amount: number;
  gasFee: number | null;
  txHash: string | null;
}

/** Every BlockchainTransactions row of `transactionId`, oldest first (06 §3.8). */
export async function getChainRows(transactionId: string): Promise<ChainRow[]> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT Id, Type, Status, Network, ToAddress, Amount, GasFee, TxHash
       FROM BlockchainTransactions WHERE TransactionId = @tx ORDER BY CreatedAt`,
    );
  return result.recordset.map((row) => ({
    id: String(row.Id).toLowerCase(),
    type: String(row.Type),
    status: String(row.Status),
    network: String(row.Network),
    toAddress: String(row.ToAddress),
    amount: Number(row.Amount),
    gasFee: row.GasFee === null ? null : Number(row.GasFee),
    txHash: row.TxHash === null ? null : String(row.TxHash),
  }));
}

/** Poll until a `type` row of `transactionId` is CONFIRMED; returns it (or the
 *  last-seen row / null on timeout). Network-agnostic sibling of
 *  pollBlockchainTxConfirmed that returns the whole row, network included. */
export async function pollChainRowConfirmed(
  transactionId: string,
  type: string,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<ChainRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 180_000);
  const interval = opts?.intervalMs ?? 3_000;
  let last: ChainRow | null = null;
  while (Date.now() < deadline) {
    const rows = (await getChainRows(transactionId)).filter((r) => r.type === type);
    last = rows.length ? rows[rows.length - 1] : null;
    if (last?.status === 'CONFIRMED') return last;
    await new Promise((res) => setTimeout(res, interval));
  }
  return last;
}

export interface TransactionNetworkRow {
  status: string;
  network: string | null;
  networkFeeAmount: number | null;
  buyerRefundAddress: string | null;
  sellerPayoutAddress: string | null;
}

/** The network columns of a transaction (06 §3.5, T147/T149). */
export async function getTransactionNetwork(
  transactionId: string,
): Promise<TransactionNetworkRow | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT Status, Network, NetworkFeeAmount, BuyerRefundAddress, SellerPayoutAddress
       FROM Transactions WHERE Id = @tx`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    status: String(row.Status),
    network: row.Network === null ? null : String(row.Network),
    networkFeeAmount: row.NetworkFeeAmount === null ? null : Number(row.NetworkFeeAmount),
    buyerRefundAddress: row.BuyerRefundAddress === null ? null : String(row.BuyerRefundAddress),
    sellerPayoutAddress: row.SellerPayoutAddress === null ? null : String(row.SellerPayoutAddress),
  };
}

/** One ItemPriceCaches row pinned at the listing price (0% deviation). Both
 *  seeded items get one — see the call site in seedHappyPath. */
async function insertPriceCache(id: string, marketHashName: string): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, id)
    .input('name', sql.NVarChar(200), marketHashName)
    .input('price', sql.Decimal(18, 2), Number(seed.price))
    .query(
      `INSERT INTO ItemPriceCaches (Id, MarketHashName, MedianPrice, LowestPrice, FetchedAt, Source,
         CreatedAt, UpdatedAt)
       VALUES (@id, @name, @price, @price, SYSUTCDATETIME(), 'STEAM_MARKET',
         SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );
}

/** Idempotently ensure the admin User exists (T108 admin-cancel scenarios).
 *  Insert-if-absent rather than delete+recreate: admin cancel writes AuditLog
 *  rows referencing this id under a NO ACTION FK, so the row must persist across
 *  tests. The token's super_admin claim is not enough (T227): the backend asks
 *  the database who the caller is now, so the super admin role and its
 *  assignment are seeded too. */
export async function ensureAdmin(): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, seed.adminId)
    .input('steamId', sql.NVarChar(20), seed.adminSteamId)
    .input('name', sql.NVarChar(100), 'E2E Admin')
    .input('roleId', sql.UniqueIdentifier, seed.adminRoleId)
    .input('assignmentId', sql.UniqueIdentifier, seed.adminUserRoleId)
    .query(
      `IF NOT EXISTS (SELECT 1 FROM Users WHERE Id = @id)
         INSERT INTO Users (Id, SteamId, SteamDisplayName, PreferredLanguage,
           MobileAuthenticatorVerified, SteamAccountCreatedAt,
           CompletedTransactionCount, IsDeactivated, IsSuspended, IsDeleted,
           TosAcceptedVersion, TosAcceptedAt, AgeConfirmedAt,
           CreatedAt, UpdatedAt)
         VALUES (@id, @steamId, @name, 'en', 1, DATEADD(DAY,-400,SYSUTCDATETIME()), 0, 0, 0, 0,
           '1.0', DATEADD(DAY,-60,SYSUTCDATETIME()), DATEADD(DAY,-60,SYSUTCDATETIME()),
           DATEADD(DAY,-60,SYSUTCDATETIME()), SYSUTCDATETIME());
       IF NOT EXISTS (SELECT 1 FROM AdminRoles WHERE Id = @roleId)
         INSERT INTO AdminRoles (Id, Name, IsSuperAdmin, IsDeleted, CreatedAt, UpdatedAt)
         VALUES (@roleId, 'E2E Super Admin', 1, 0, SYSUTCDATETIME(), SYSUTCDATETIME());
       IF NOT EXISTS (SELECT 1 FROM AdminUserRoles WHERE Id = @assignmentId)
         INSERT INTO AdminUserRoles (Id, UserId, AdminRoleId, AssignedAt, IsDeleted, CreatedAt, UpdatedAt)
         VALUES (@assignmentId, @id, @roleId, SYSUTCDATETIME(), 0, SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );
}

/** Insert the buyer User (registered STEAM_ID party). */
async function insertBuyer(): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, seed.buyerId)
    .input('steamId', sql.NVarChar(20), seed.buyerSteamId)
    .input('name', sql.NVarChar(100), 'E2E Buyer')
    .query(
      `INSERT INTO Users (Id, SteamId, SteamDisplayName, PreferredLanguage,
         MobileAuthenticatorVerified, SteamAccountCreatedAt,
         CompletedTransactionCount, IsDeactivated, IsSuspended, IsDeleted,
         TosAcceptedVersion, TosAcceptedAt, AgeConfirmedAt,
         CreatedAt, UpdatedAt)
       VALUES (@id, @steamId, @name, 'en', 1, DATEADD(DAY,-400,SYSUTCDATETIME()), 0, 0, 0, 0,
         '1.0', DATEADD(DAY,-60,SYSUTCDATETIME()), DATEADD(DAY,-60,SYSUTCDATETIME()),
         DATEADD(DAY,-60,SYSUTCDATETIME()), SYSUTCDATETIME());`,
    );
}

/** Notification types produced for the seeded parties (WP19 assertion).
 *  Includes duplicates (no DISTINCT) so callers can assert per-party fan-out
 *  (e.g. TRANSACTION_COMPLETED is written for seller + buyer). */
export async function getNotificationTypes(): Promise<string[]> {
  const p = await getPool();
  const result = await p
    .request()
    .input('s', sql.UniqueIdentifier, seed.sellerId)
    .input('b', sql.UniqueIdentifier, seed.buyerId)
    .query('SELECT Type FROM Notifications WHERE IsDeleted = 0 AND UserId IN (@s,@b)');
  return result.recordset.map((row) => String(row.Type));
}

/** Poll notifications until every `expected` type is present (or timeout). The
 *  COMPLETED status flip (PayoutCompletedConsumer's own SaveChanges) can commit
 *  a few ms before the notification rows (deferred to the outbox unit-of-work),
 *  so a single read right after COMPLETED could race. Returns the last-seen set. */
export async function pollNotificationTypes(
  expected: string[],
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<string[]> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 30_000);
  const interval = opts?.intervalMs ?? 2_000;
  let types: string[] = [];
  while (Date.now() < deadline) {
    types = await getNotificationTypes();
    if (expected.every((t) => types.includes(t))) return types;
    await new Promise((res) => setTimeout(res, interval));
  }
  return types;
}

/** Recipient UserIds (lower-cased, within the seeded seller + buyer) of every
 *  inbox row of `type`. Lets a test assert WHICH party a notification reached,
 *  which `getNotificationTypes` cannot: presence proves a producer fired, not
 *  that it addressed the right side. Used for DELIVERY_EXPECTED (T140), whose
 *  recipient flipped from buyer to seller in v3.0 — the type being present
 *  while addressed to the buyer would leave the seller just as unprompted as
 *  the gap T140 closed, and the type-only assertion would stay green. */
export async function getNotificationRecipients(type: string): Promise<string[]> {
  const p = await getPool();
  const result = await p
    .request()
    .input('s', sql.UniqueIdentifier, seed.sellerId)
    .input('b', sql.UniqueIdentifier, seed.buyerId)
    .input('t', sql.NVarChar, type)
    .query(
      'SELECT UserId FROM Notifications WHERE IsDeleted = 0 AND Type = @t AND UserId IN (@s,@b)',
    );
  return result.recordset.map((row) => String(row.UserId).toLowerCase());
}

/** Poll until every `expected` recipient has a TRANSACTION_CANCELLED inbox row,
 *  then return the distinct recipient UserIds (lower-cased, within the seeded
 *  seller + buyer). Lets a test assert the exact fan-out: seller-cancel → buyer
 *  only (03 §2.5), buyer-cancel → seller only (03 §3.3), admin-cancel → both
 *  (03 §8.7). */
export async function pollCancelledNoticeRecipients(
  expected: string[],
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<string[]> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 30_000);
  const interval = opts?.intervalMs ?? 2_000;
  const want = expected.map((e) => e.toLowerCase());
  let recipients: string[] = [];
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('s', sql.UniqueIdentifier, seed.sellerId)
      .input('b', sql.UniqueIdentifier, seed.buyerId)
      .query(
        `SELECT DISTINCT UserId FROM Notifications
         WHERE IsDeleted = 0 AND Type = 'TRANSACTION_CANCELLED' AND UserId IN (@s, @b)`,
      );
    recipients = result.recordset.map((row) => String(row.UserId).toLowerCase());
    if (want.every((e) => recipients.includes(e))) return recipients;
    await new Promise((res) => setTimeout(res, interval));
  }
  return recipients;
}

// T137a — two custody-era helpers were removed here, and they have NO P2P
// successor (T138 must not look for one):
//
//   pollRefundOfferAccepted(txId)  read TradeOffers WHERE Direction =
//     'RETURN_TO_SELLER'. It proved the escrowed item went back to the seller
//     after a cancel. In P2P the item never leaves the seller before
//     PAYMENT_RECEIVED, so a cancel has no return leg to observe. T138
//     correction: this note used to say the cancel response's `itemReturned`
//     field "is the whole story" — that field does not exist either. v3.0
//     dropped it from CancelTransactionResponse and from the admin cancel /
//     release-hold responses, because a platform that never holds the item can
//     never report returning one. What a pre-payment cancel has to say is that
//     no money moved: `paymentRefunded: false`, and no BUYER_REFUND row.
//
//   getBotEscrowCount()           read PlatformSteamBots.ActiveEscrowCount
//     (06 §3.10) to prove the platform's escrow slot was taken/released. There
//     is no platform inventory in P2P; the equivalent question ("is the item
//     still with the seller?") is answered by the Steam inventory read the
//     delivery-verification round already performs.

export interface BuyerRefundRow {
  status: string;
  amount: string;
  toAddress: string;
}

/** Poll until the BUYER_REFUND blockchain transfer for `transactionId` reaches
 *  CONFIRMED. The dispatch + confirmation Hangfire jobs run on a per-minute
 *  cadence, so the timeout is generous. Returns the row (last-seen on timeout),
 *  or null if no BUYER_REFUND row was ever queued. */
export async function pollBuyerRefundConfirmed(
  transactionId: string,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<BuyerRefundRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 180_000);
  const interval = opts?.intervalMs ?? 3_000;
  let last: BuyerRefundRow | null = null;
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('tx', sql.UniqueIdentifier, transactionId)
      .query(
        `SELECT Status, Amount, ToAddress FROM BlockchainTransactions
         WHERE TransactionId = @tx AND Type = 'BUYER_REFUND'`,
      );
    if (result.recordset.length) {
      const row = result.recordset[0];
      last = {
        status: String(row.Status),
        amount: String(row.Amount),
        toAddress: String(row.ToAddress),
      };
      if (last.status === 'CONFIRMED') return last;
    }
    await new Promise((res) => setTimeout(res, interval));
  }
  return last;
}

/** The exact amount the buyer is expected to pay into the deposit address
 *  (PaymentAddress.ExpectedAmount) — the listing price plus the buyer-side
 *  commission (≈102 for a 100 listing; 02 §4.6). Used by the §5.2 overpayment
 *  test so the asserted excess (received − expected) does not hard-code the fee.
 *  Returns -1 when no PaymentAddress exists yet. */
export async function getExpectedAmount(transactionId: string): Promise<number> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 ExpectedAmount FROM PaymentAddresses
       WHERE TransactionId = @tx AND IsDeleted = 0
       ORDER BY CreatedAt DESC`,
    );
  return result.recordset.length ? Number(result.recordset[0].ExpectedAmount) : -1;
}

/** Allow-list of BlockchainTransaction.Type values an e2e test polls for. The
 *  value is a bound parameter (never interpolated), but the union keeps callers
 *  honest about which rows the harness expects. */
export type BlockchainTxType =
  | 'BUYER_PAYMENT'
  | 'BUYER_REFUND'
  | 'EXCESS_REFUND'
  | 'INCORRECT_AMOUNT_REFUND'
  | 'WRONG_TOKEN_REFUND'
  | 'LATE_PAYMENT_REFUND'
  | 'SPAM_TOKEN_INCOMING';

/** Poll until a BlockchainTransaction of `type` for `transactionId` reaches
 *  CONFIRMED, then return its row. Generalises pollBuyerRefundConfirmed for the
 *  T110 payment-edge-case refund rows (INCORRECT_AMOUNT_REFUND / EXCESS_REFUND /
 *  WRONG_TOKEN_REFUND / LATE_PAYMENT_REFUND) and the §5.3a SPAM_TOKEN_INCOMING
 *  audit row (which the backend writes directly at terminal CONFIRMED). The fake
 *  blockchain sidecar auto-confirms outgoing transfers, so refund rows reach
 *  CONFIRMED on the per-minute dispatch + confirmation cadence with no extra
 *  control call. Returns the last-seen row (or null if none was ever written). */
export async function pollBlockchainTxConfirmed(
  transactionId: string,
  type: BlockchainTxType,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<BuyerRefundRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 180_000);
  const interval = opts?.intervalMs ?? 3_000;
  let last: BuyerRefundRow | null = null;
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('tx', sql.UniqueIdentifier, transactionId)
      .input('type', sql.NVarChar(40), type)
      .query(
        `SELECT TOP 1 Status, Amount, ToAddress FROM BlockchainTransactions
         WHERE TransactionId = @tx AND Type = @type
         ORDER BY CreatedAt DESC`,
      );
    if (result.recordset.length) {
      const row = result.recordset[0];
      last = {
        status: String(row.Status),
        amount: String(row.Amount),
        toAddress: String(row.ToAddress),
      };
      if (last.status === 'CONFIRMED') return last;
    }
    await new Promise((res) => setTimeout(res, interval));
  }
  return last;
}

/** Poll until every `expected` recipient has an inbox row of `type`, then
 *  return the distinct recipient UserIds (lower-cased, within the seeded seller
 *  + buyer). Generalises pollCancelledNoticeRecipients for the T110
 *  payment-edge-case notifications (INSUFFICIENT_PAYMENT / OVERPAYMENT_REFUNDED /
 *  WRONG_TOKEN_REFUND / LATE_PAYMENT_REFUNDED — all buyer-targeted). */
export async function pollNotificationRecipients(
  type: string,
  expected: string[],
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<string[]> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 30_000);
  const interval = opts?.intervalMs ?? 2_000;
  const want = expected.map((e) => e.toLowerCase());
  let recipients: string[] = [];
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('s', sql.UniqueIdentifier, seed.sellerId)
      .input('b', sql.UniqueIdentifier, seed.buyerId)
      .input('type', sql.NVarChar(64), type)
      .query(
        `SELECT DISTINCT UserId FROM Notifications
         WHERE IsDeleted = 0 AND Type = @type AND UserId IN (@s, @b)`,
      );
    recipients = result.recordset.map((row) => String(row.UserId).toLowerCase());
    if (want.every((e) => recipients.includes(e))) return recipients;
    await new Promise((res) => setTimeout(res, interval));
  }
  return recipients;
}

/** Phase-deadline columns on the Transactions table (06 §3.5). Fixed allow-list
 *  — the value is interpolated into SQL, so it must never come from free input.
 *
 *  T137a: the two custody-era names were renamed by T117's phase-preserving
 *  rename (migration 20260809162642_T117_P2P_Pivot):
 *    TradeOfferToSellerDeadline → SellerConfirmDeadline
 *    TradeOfferToBuyerDeadline  → DeliveryDeadline
 *  The allow-list carried the dead names, so any backdate/set call using them
 *  would have hit "Invalid column name" — the next wall behind the dropped
 *  tables. Call sites were swapped along the migration's own mapping; whether a
 *  P2P flow should still lean on that phase at all is T138's question. */
export type DeadlineColumn =
  | 'AcceptDeadline'
  | 'SellerConfirmDeadline'
  | 'PaymentDeadline'
  | 'DeliveryDeadline';

const DEADLINE_COLUMNS: ReadonlySet<DeadlineColumn> = new Set([
  'AcceptDeadline',
  'SellerConfirmDeadline',
  'PaymentDeadline',
  'DeliveryDeadline',
]);

/** Push a phase deadline into the past so the DeadlineScannerJob (05 §4.4) fires
 *  Timeout on its next sweep. This is the e2e lever for 03 §4 — all e2e timeouts
 *  are 60 minutes, so a real-clock wait is impossible; backdating the column and
 *  letting the production scanner do the rest keeps the timeout path itself
 *  unmocked. `column` is validated against the allow-list before interpolation;
 *  the offset is a bound int parameter. */
export async function backdateDeadline(
  transactionId: string,
  column: DeadlineColumn,
  minutesInPast = 5,
): Promise<void> {
  if (!DEADLINE_COLUMNS.has(column)) {
    throw new Error(`backdateDeadline: unknown deadline column ${column}`);
  }
  const p = await getPool();
  await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .input('mins', sql.Int, minutesInPast)
    .query(
      `UPDATE Transactions
       SET ${column} = DATEADD(MINUTE, -@mins, SYSUTCDATETIME())
       WHERE Id = @tx`,
    );
}

// T138 — `setDeadlineFromNow` was removed here. It was the forward mirror of
// backdateDeadline, and it existed for exactly one caller: the STEAM_OUTAGE
// scenario parked a transaction in TRADE_OFFER_SENT_TO_SELLER, a state the fake's
// trade webhook produced WITHOUT going through the production deadline stamp, so
// the column was null and a freeze there would have captured a zero remainder.
// The scenario had to fabricate a live window before it could freeze one.
//
// P2P has no such state left. Every freezable phase is now entered through a
// production endpoint that arms its own deadline — accept arms
// SellerConfirmDeadline, confirm-ready arms PaymentDeadline, ConfirmPayment arms
// DeliveryDeadline — so a test that reaches a state honestly finds a real
// remainder waiting for it, and one that needs a fabricated deadline is testing
// a state the flow cannot actually produce.

export interface MonitoringRow {
  status: string;
  expiresAt: Date | null;
}

/** Poll the deposit PaymentAddress until its MonitoringStatus enters a
 *  POST_CANCEL_* window — the observable proof that late-payment monitoring was
 *  (re)started after a payment timeout (03 §4.3 step 4, 08 §3.4). The starter
 *  stamps POST_CANCEL_24H + MonitoringExpiresAt = cancelledAt + 24h. Returns the
 *  last-seen row (or null when no PaymentAddress exists). */
export async function pollPostCancelMonitoring(
  transactionId: string,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<MonitoringRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 60_000);
  const interval = opts?.intervalMs ?? 2_000;
  let last: MonitoringRow | null = null;
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('tx', sql.UniqueIdentifier, transactionId)
      .query(
        `SELECT TOP 1 MonitoringStatus, MonitoringExpiresAt FROM PaymentAddresses
         WHERE TransactionId = @tx AND IsDeleted = 0`,
      );
    if (result.recordset.length) {
      const row = result.recordset[0];
      last = {
        status: String(row.MonitoringStatus),
        expiresAt: row.MonitoringExpiresAt ? new Date(row.MonitoringExpiresAt) : null,
      };
      if (last.status.startsWith('POST_CANCEL')) return last;
    }
    await new Promise((res) => setTimeout(res, interval));
  }
  return last;
}

export interface FraudFlagRow {
  id: string;
  scope: string;
  type: string;
  status: string;
}

/** Read the most recent FraudFlag attached to `transactionId` (06 §3.12) — the
 *  pre-create flag the fraud engine stages when a price-deviation / high-volume
 *  rule trips during create (03 §7.1–§7.2). Returns null when none exists, so a
 *  test can assert both "flagged" and "not flagged". */
export async function getFlagForTransaction(transactionId: string): Promise<FraudFlagRow | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 Id, Scope, Type, Status FROM FraudFlags
       WHERE TransactionId = @tx
       ORDER BY CreatedAt DESC`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    id: String(row.Id),
    scope: String(row.Scope),
    type: String(row.Type),
    status: String(row.Status),
  };
}

/** Insert an ACCOUNT_LEVEL FraudFlag (TransactionId NULL, PENDING) for `userId`
 *  — the e2e lever for 03 §7.3/§7.4 "hesap flag'i". An active account flag
 *  (Status != REJECTED) makes the user fail the transaction-creation eligibility
 *  gate (AccountFlagChecker → ACCOUNT_FLAGGED), i.e. the fund-flow block. Uses the
 *  fixed seed.accountFlagId so the test can reject it by id to unblock. Enum
 *  columns are stored as their string names (06 §4 convention; FraudFlag CHECK
 *  constraints compare against 'ACCOUNT_LEVEL'/'PENDING'). RowVersion is a
 *  SQL Server rowversion — omitted so the server generates it. */
export async function insertAccountFlag(
  userId: string,
  opts?: { flagId?: string; type?: string },
): Promise<string> {
  const flagId = opts?.flagId ?? seed.accountFlagId;
  const p = await getPool();
  await p
    .request()
    .input('id', sql.UniqueIdentifier, flagId)
    .input('uid', sql.UniqueIdentifier, userId)
    .input('type', sql.NVarChar(40), opts?.type ?? 'ABNORMAL_BEHAVIOR')
    .input(
      'details',
      sql.NVarChar(sql.MAX),
      '{"pattern":"E2E_ACCOUNT_FLAG","description":"T111 fund-flow block"}',
    )
    .query(
      `INSERT INTO FraudFlags (Id, UserId, TransactionId, ReviewedByAdminId, Scope, Type,
         Status, Details, AdminNote, ReviewedAt, IsDeleted, DeletedAt, CreatedAt, UpdatedAt)
       VALUES (@id, @uid, NULL, NULL, 'ACCOUNT_LEVEL', @type,
         'PENDING', @details, NULL, NULL, 0, NULL, SYSUTCDATETIME(), SYSUTCDATETIME());`,
    );
  return flagId;
}

/** Admin-tunable SystemSetting keys (06 §3.17) an e2e test may rewrite to drive
 *  a fraud rule deterministically. The value is a bound parameter; the union
 *  keeps callers honest about which knobs the harness touches. */
export type FraudSettingKey =
  | 'high_volume_amount_threshold'
  | 'high_volume_count_threshold'
  | 'price_deviation_threshold';

/** Read a SystemSetting value by key ([Key] is a reserved word → bracketed).
 *  Returns null when the row is unconfigured/absent — lets a test capture the
 *  e2e default before overriding it, then restore the exact prior value. */
export async function getSystemSetting(key: FraudSettingKey): Promise<string | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('k', sql.NVarChar(100), key)
    .query(`SELECT Value FROM SystemSettings WHERE [Key] = @k`);
  if (!result.recordset.length) return null;
  const v = result.recordset[0].Value;
  return v === null || v === undefined ? null : String(v);
}

/** Set a SystemSetting value by key (IsConfigured=1). The fraud pre-check reads
 *  SystemSetting rows directly (no cache), so the change is visible to the very
 *  next create. Used by the high-volume scenario to drop the threshold low
 *  enough that a single prior transaction trips the rule; the test restores the
 *  prior value in a finally block. */
export async function setSystemSetting(key: FraudSettingKey, value: string): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('k', sql.NVarChar(100), key)
    .input('v', sql.NVarChar(200), value)
    .query(
      `UPDATE SystemSettings
       SET Value = @v, IsConfigured = 1, UpdatedAt = SYSUTCDATETIME()
       WHERE [Key] = @k`,
    );
}

export interface HoldStateRow {
  status: string;
  isOnHold: boolean;
  timeoutFreezeReason: string | null;
  timeoutFrozenAt: Date | null;
  timeoutRemainingSeconds: number | null;
  previousStatusBeforeHold: number | null;
}

/** Read the emergency-hold + timeout-freeze columns of a transaction (06 §3.5).
 *  Backs the T112 assertions that an apply-hold stamps IsOnHold +
 *  TimeoutFreezeReason=EMERGENCY_HOLD + the freeze trio (TimeoutFrozenAt +
 *  TimeoutRemainingSeconds), and that a release clears them (or, for a rejected
 *  ITEM_DELIVERED cancel, that the hold survives). Status + TimeoutFreezeReason
 *  are stored as their string names (06 §4; the CK_Transactions_* constraints
 *  compare against 'EMERGENCY_HOLD'). Returns null when the row is missing. */
export async function getTransactionHoldState(transactionId: string): Promise<HoldStateRow | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 Status, IsOnHold, TimeoutFreezeReason, TimeoutFrozenAt,
              TimeoutRemainingSeconds, PreviousStatusBeforeHold
       FROM Transactions WHERE Id = @tx`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    status: String(row.Status),
    isOnHold: Boolean(row.IsOnHold),
    timeoutFreezeReason: row.TimeoutFreezeReason === null ? null : String(row.TimeoutFreezeReason),
    timeoutFrozenAt: row.TimeoutFrozenAt ? new Date(row.TimeoutFrozenAt) : null,
    timeoutRemainingSeconds:
      row.TimeoutRemainingSeconds === null ? null : Number(row.TimeoutRemainingSeconds),
    previousStatusBeforeHold:
      row.PreviousStatusBeforeHold === null ? null : Number(row.PreviousStatusBeforeHold),
  };
}

export interface SettlementStateRow {
  status: string;
  deliveryRoundAt: Date | null;
  deliveryVerifiedAt: Date | null;
  payoutEligibleAt: Date | null;
  settlementVerifiedAt: Date | null;
  deliveredBuyerAssetId: string | null;
  buyerBaselineClassCount: number | null;
  buyerBaselineCapturedAt: Date | null;
  hasActiveDispute: boolean;
  /** T172g — stamped by every settlement round, including the ones that conclude
   *  nothing; proves the job READ the buyer's partner inventory. */
  settlementCheckedAt: Date | null;
  /** T172g — first context-2 sighting of the item's trace at the buyer; null
   *  while the item is still trade protected (context 16). */
  settlementUnprotectedFirstSeenAt: Date | null;
  settlementEscalatedAt: Date | null;
  settlementEscalationReason: string | null;
}

/** Read the delivery + settlement columns of a transaction (06 §3.5, T125/T129).
 *  These are the fields the 02 §9.2 evidence engine and the 02 §4.5.1 settlement
 *  window write, and none of them is projected by the detail endpoint in a form
 *  a test can assert precisely — the API surfaces a phase label, not a stamp. */
export async function getSettlementState(
  transactionId: string,
): Promise<SettlementStateRow | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 Status, DeliveryRoundAt, DeliveryVerifiedAt, PayoutEligibleAt, SettlementVerifiedAt,
              DeliveredBuyerAssetId, BuyerBaselineClassCount, BuyerBaselineCapturedAt,
              HasActiveDispute, SettlementCheckedAt, SettlementUnprotectedFirstSeenAt,
              SettlementEscalatedAt, SettlementEscalationReason
       FROM Transactions WHERE Id = @tx`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    status: String(row.Status),
    deliveryRoundAt: row.DeliveryRoundAt ? new Date(row.DeliveryRoundAt) : null,
    deliveryVerifiedAt: row.DeliveryVerifiedAt ? new Date(row.DeliveryVerifiedAt) : null,
    payoutEligibleAt: row.PayoutEligibleAt ? new Date(row.PayoutEligibleAt) : null,
    settlementVerifiedAt: row.SettlementVerifiedAt ? new Date(row.SettlementVerifiedAt) : null,
    deliveredBuyerAssetId:
      row.DeliveredBuyerAssetId === null ? null : String(row.DeliveredBuyerAssetId),
    buyerBaselineClassCount:
      row.BuyerBaselineClassCount === null ? null : Number(row.BuyerBaselineClassCount),
    buyerBaselineCapturedAt: row.BuyerBaselineCapturedAt
      ? new Date(row.BuyerBaselineCapturedAt)
      : null,
    hasActiveDispute: Boolean(row.HasActiveDispute),
    settlementCheckedAt: row.SettlementCheckedAt ? new Date(row.SettlementCheckedAt) : null,
    settlementUnprotectedFirstSeenAt: row.SettlementUnprotectedFirstSeenAt
      ? new Date(row.SettlementUnprotectedFirstSeenAt)
      : null,
    settlementEscalatedAt: row.SettlementEscalatedAt ? new Date(row.SettlementEscalatedAt) : null,
    settlementEscalationReason:
      row.SettlementEscalationReason === null || row.SettlementEscalationReason === undefined
        ? null
        : String(row.SettlementEscalationReason),
  };
}

/** Bring a delivered transaction's settlement window forward to NOW — the e2e
 *  form of the DEPLOY_RUNBOOK §G.4 control-10a rehearsal shortcut.
 *
 *  `payout_settlement_days` has a HARD floor of 7 (SystemSettingsValidator, 02
 *  §16.2) because it must cover Steam's 7-day trade-reversal window, so no
 *  setting change can make the queue observable inside one CI leg. Back-dating
 *  the eligibility clock is the documented alternative, and it fakes ONLY the
 *  clock: the row merely becomes a CANDIDATE for `settlement-verification`,
 *  which still re-reads the buyer's partner inventory for real and only stamps
 *  `SettlementVerifiedAt` because the item is genuinely there, unprotected, on
 *  two readings (T172g — see {@link releaseProtectionAndOpenSettlement}, which
 *  is what a scenario that reaches COMPLETED calls);
 *  `seller-payout-queue` then requires that stamp as a precondition. The
 *  verdict is never faked — which is exactly why this shortcut is safe here and
 *  forbidden in production, where the waiting IS the protection. */
export async function setPayoutEligibleNow(transactionId: string): Promise<void> {
  const p = await getPool();
  await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(`UPDATE Transactions SET PayoutEligibleAt = SYSUTCDATETIME() WHERE Id = @tx`);
}

/** T172g — the full e2e form of "the settlement window has run out AND Steam's
 *  trade protection is over": end the protection of the item the BUYER now holds
 *  (context 16 → 2, `buyerAssetId` = the `newAssetId` the trade answered with —
 *  Steam rotates the id, 06 §8.4) and bring the eligibility clock forward.
 *
 *  Both halves are needed since the trace settlement: a trade made through the
 *  fake leaves the receiver's copy protected for 7 days, and the job only waits
 *  while it sees the item in context 16. Like {@link setPayoutEligibleNow} this
 *  moves the world the job reads, never its verdict: it still reads the buyer's
 *  partner inventory twice (≥ 1 minute apart, see seedHappyPath) before it
 *  stamps `SettlementVerifiedAt`. Protection first, clock second — the other
 *  order would let a tick land in between and read a still-protected item. */
export async function releaseProtectionAndOpenSettlement(
  transactionId: string,
  buyerAssetId: string,
  buyerSteamId: string = seed.buyerSteamId,
): Promise<void> {
  const expired = await expireFakeProtection(buyerSteamId, buyerAssetId);
  if (!expired.ok) {
    throw new Error(
      `[e2e:db] ending the protection of ${buyerAssetId} failed (${expired.status}): ` +
        JSON.stringify(expired.body),
    );
  }
  await setPayoutEligibleNow(transactionId);
}

/** Poll the settlement columns until `until` holds (or timeout). Returns the
 *  last-seen row so a timeout reports WHY the condition never came. */
export async function pollSettlementState(
  transactionId: string,
  until: (state: SettlementStateRow) => boolean,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<SettlementStateRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? SETTLEMENT_POLL_TIMEOUT_MS);
  const interval = opts?.intervalMs ?? 5_000;
  let last: SettlementStateRow | null = null;
  while (Date.now() < deadline) {
    last = await getSettlementState(transactionId);
    if (last && until(last)) return last;
    await new Promise((res) => setTimeout(res, interval));
  }
  return last;
}

/** Generous ceiling for ONE settlement verdict on the trace route. Since T172r a
 *  row in its fast window is read every 20 seconds and a verdict needs two
 *  context-2 sightings ≥ 1 minute apart (seeded), so ~1.5 minutes is typical;
 *  the ceiling dates from the five-minute cron and only bounds a failure. */
export const SETTLEMENT_POLL_TIMEOUT_MS = 780_000;

/** Poll until `SettlementVerifiedAt` is stamped — the 02 §4.5.1 re-read that
 *  `seller-payout-queue` requires before it queues anything. Since T172g that is
 *  two separate reads (see {@link SETTLEMENT_POLL_TIMEOUT_MS}).
 *  Returns the last-seen row so a timeout reports WHY it never came. */
export function pollSettlementVerified(
  transactionId: string,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<SettlementStateRow | null> {
  return pollSettlementState(transactionId, (s) => s.settlementVerifiedAt !== null, opts);
}

export interface DisputeRow {
  id: string;
  type: string;
  status: string;
  openedByUserId: string;
  systemCheckResult: string | null;
}

/** Poll for the Dispute attached to `transactionId` (06 §3.11). The misdelivery
 *  escalation opens one from the SYSTEM actor rather than from the buyer (02
 *  §9.2: "işlem sessizce iptal edilmez, otomatik olarak dispute'a yükseltilir"),
 *  and it lands on the DeadlineScannerJob's own cadence — hence a poll rather
 *  than a read. Returns null when none was ever opened, which is what the
 *  seller-fault cancel scenario asserts. */
export async function pollDisputeForTransaction(
  transactionId: string,
  opts?: { timeoutMs?: number; intervalMs?: number },
): Promise<DisputeRow | null> {
  const deadline = Date.now() + (opts?.timeoutMs ?? 90_000);
  const interval = opts?.intervalMs ?? 3_000;
  while (Date.now() < deadline) {
    const p = await getPool();
    const result = await p
      .request()
      .input('tx', sql.UniqueIdentifier, transactionId)
      .query(
        `SELECT TOP 1 Id, Type, Status, OpenedByUserId, SystemCheckResult FROM Disputes
         WHERE TransactionId = @tx AND IsDeleted = 0
         ORDER BY CreatedAt DESC`,
      );
    if (result.recordset.length) {
      const row = result.recordset[0];
      return {
        id: String(row.Id),
        type: String(row.Type),
        status: String(row.Status),
        openedByUserId: String(row.OpenedByUserId).toLowerCase(),
        systemCheckResult: row.SystemCheckResult === null ? null : String(row.SystemCheckResult),
      };
    }
    await new Promise((res) => setTimeout(res, interval));
  }
  return null;
}

/** Read the newest DeliveryEvidenceCaptures row for `transactionId` (06 §3.5a).
 *  Append-only, written by every delivery-verification round that OBSERVED
 *  something; `verdict` is the DeliveryVerdict name and `evidence` the
 *  DeliveryEvidence flags as an int. DEPLOY_RUNBOOK §H.3 reads these rows to
 *  decide when the launch gate may be opened, so the e2e assertion doubles as a
 *  check that the launch-gate evidence trail is actually being written. */
export async function getLatestDeliveryCapture(
  transactionId: string,
): Promise<{ verdict: string; evidence: number; autoReleaseGated: boolean } | null> {
  const p = await getPool();
  const result = await p
    .request()
    .input('tx', sql.UniqueIdentifier, transactionId)
    .query(
      `SELECT TOP 1 Verdict, Evidence, AutoReleaseGated FROM DeliveryEvidenceCaptures
       WHERE TransactionId = @tx
       ORDER BY Id DESC`,
    );
  if (!result.recordset.length) return null;
  const row = result.recordset[0];
  return {
    verdict: String(row.Verdict),
    evidence: Number(row.Evidence),
    autoReleaseGated: Boolean(row.AutoReleaseGated),
  };
}

export async function closePool(): Promise<void> {
  if (pool) {
    await pool.close();
    pool = null;
  }
}
