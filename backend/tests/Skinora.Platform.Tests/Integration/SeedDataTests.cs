using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Platform.Tests.Integration;

/// <summary>
/// Integration tests for the T26 + T30 + T34 + T43 + T55 + T56 + T63a + T63b + T72 + T73 + T74 + T76 EF Core seed contracts (06 §8.9):
/// SYSTEM user, SystemHeartbeat singleton, and 56 SystemSetting rows
/// (28 T26 platform parameters + 2 T30 access-control settings +
/// 2 T34 wallet address cooldown settings + 2 T43 reputation thresholds +
/// 2 T55 dormant-account fraud thresholds +
/// 1 T56 multi-account exchange address allowlist +
/// 4 T63a platform.maintenance.{active,type,message,planned_end} settings +
/// 8 T63b retention.{outbox,processed_event,external_idempotency,orphan_notification,user_login_log}_days
/// and retention.batch_size_{outbox,notification,user_login_log} settings +
/// 1 T72 blockchain.refund_gas_fee_estimate_usdt setting +
/// 1 T73 blockchain.transfer_retry_intervals_minutes setting +
/// 2 T74 blockchain.sweep_{energy_delegation,trx_fallback}_sun settings +
/// 1 T76 reconciliation.schedule_cron setting).
/// </summary>
public class SeedDataTests : IntegrationTestBase
{
    static SeedDataTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemUser_IsPresent_With_Sentinel_SteamId_And_Deactivated()
    {
        // Soft-delete filter is global: the seed row must be IsDeleted = false
        // to survive it. Double-check by querying both the filter-visible and
        // filter-ignored result sets.
        var visible = await Context.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == SeedConstants.SystemUserId);

        Assert.NotNull(visible);
        Assert.Equal(SeedConstants.SystemSteamId, visible!.SteamId);
        Assert.Equal("System", visible.SteamDisplayName);
        Assert.True(visible.IsDeactivated);
        Assert.False(visible.MobileAuthenticatorVerified);
        Assert.False(visible.IsDeleted);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemHeartbeat_IsSingleton_With_Id_One()
    {
        var rows = await Context.Set<SystemHeartbeat>().ToListAsync();
        Assert.Single(rows);
        Assert.Equal(SeedConstants.SystemHeartbeatId, rows[0].Id);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemSettings_Has_56_Rows_With_Unique_Keys()
    {
        // 28 T26 platform parameters + 2 T30 access-control settings +
        // 2 T34 wallet address cooldown settings + 2 T43 reputation thresholds +
        // 2 T55 dormant-account fraud thresholds +
        // 1 T56 multi-account exchange address allowlist +
        // 4 T63a platform.maintenance.{active,type,message,planned_end} settings +
        // 8 T63b retention.* settings (5 age windows + 3 batch sizes) +
        // 1 T72 blockchain.refund_gas_fee_estimate_usdt setting +
        // 1 T73 blockchain.transfer_retry_intervals_minutes setting +
        // 2 T74 blockchain.sweep_{energy_delegation,trx_fallback}_sun settings +
        // 1 T76 reconciliation.schedule_cron setting +
        // 2 T77 hot_wallet.{monitor_cron,trx_balance_minimum} settings +
        // 1 WP1 blockchain.payout_gas_fee_estimate_usdt setting +
        // 1 T125 delivery.inventory_evidence_auto_release_enabled launch gate +
        // 3 T129 settlement settings (payout_settlement_days,
        //   settlement.unreadable_escalation_hours,
        //   settlement.reversal_auto_refund_enabled).
        // + 1 blockchain.max_charged_gas_fee_usdt ceiling (2026-09-04 gas fee round).
        // + 3 non_delivery_{window_days,flag_count,suspend_count} (2026-09-16, 02 §14.2).
        // − 1 blockchain.sweep_energy_delegation_sun (2026-09-16 hybrid energy decision:
        //   the delegated amount is computed per transfer, so the fixed knob was removed).
        // − 2 reconciliation.{hot,cold}_wallet_address (2026-09-16 custody round:
        //   the platform's own destinations became deployment configuration —
        //   a MANAGE_SETTINGS admin could otherwise redirect sweeps and
        //   consolidation; see IPlatformWalletAddressProvider. The catalog
        //   still lists them, read-only, so the panel shows what is configured).
        // + 8 T148 blockchain.ethereum.* per-network rows (05 §3.3a, 06 §3.17 —
        //   seed indices 68–75, T142 values; Ethereum's hot/cold addresses are
        //   env-sourced catalogue entries, not rows).
        // + 3 T149 network fee policy rows (seed indices 76–78: TRON fee line
        //   buffer + fallback, Ethereum minimum-refund multiplier).
        // + 2 T169 rows (seed indices 79–80: TRON's own minimum price and the
        //   outbound.auto_send_enabled payout/refund launch gate).
        // + 2 T169a rows (seed indices 81–82: the per-network deposit refund
        //   daily limit, 100 each)
        // + 1 T172a outbound.dispatch_paused (seed index 83: the dispatcher's
        //   stop switch for the post-restore window, DEPLOY_RUNBOOK §N.8).
        // + 3 T172g trace settlement rows (seed indices 84–86:
        //   settlement.unprotected_second_sighting_minutes,
        //   settlement.trace_read_interval_minutes,
        //   settlement.protection_overdue_hours).
        // + 2 T172s site-visit rows (seed indices 87–88: retention.visit_days,
        //   monitoring.visit_event_daily_cap).
        var rows = await Context.Set<SystemSetting>().ToListAsync();
        Assert.Equal(129, rows.Count);
        Assert.Equal(129, rows.Select(r => r.Key).Distinct().Count());
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_T172g_Trace_Settlement_Rows_Ship_Configured_With_Their_Defaults()
    {
        // T172g (02 §4.5.1): two context-2 sightings ≥ 10 min apart (T172r; 60 before), re-read
        // every 15 min outside the fast window, context 16 past 48 h → admin; payout_settlement_days
        // 8 → 7 (owner decision S3/K3).
        var rows = await Context.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key.StartsWith("settlement.") || s.Key == "payout_settlement_days")
            .ToDictionaryAsync(s => s.Key);

        Assert.Equal("10", rows["settlement.unprotected_second_sighting_minutes"].Value);
        Assert.Equal("15", rows["settlement.trace_read_interval_minutes"].Value);
        Assert.Equal("48", rows["settlement.protection_overdue_hours"].Value);
        Assert.Equal("7", rows["payout_settlement_days"].Value);
        Assert.All(
            new[]
            {
                "settlement.unprotected_second_sighting_minutes",
                "settlement.trace_read_interval_minutes",
                "settlement.protection_overdue_hours",
            },
            key =>
            {
                Assert.True(rows[key].IsConfigured);
                Assert.Equal("int", rows[key].DataType);
                Assert.Equal("Settlement", rows[key].Category);
            });
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemSettings_Defaulted_Parameters_Are_Configured()
    {
        // 06 §3.17 + 02 §21.1 + 02 §12.3 + 02 §13 + 02 §14.3 + 07 §10.2 + T63b retention + T72 refund estimate + T73 retry intervals + T74 sweep amounts + T76 reconciliation cron + T77 hot wallet monitor + TRX floor:
        // 44 rows ship with a documented default (8 T26 + 2 T30 + 2 T34 + 2 T43 + 1 T55
        // + 1 T56 + 4 T63a + 8 T63b + 1 T72 + 1 T73 + 2 T74 + 3 T76 + 2 T77 + 1 WP1
        // + 1 WP4a price_deviation_threshold=1.0
        // + 1 WP12 timeout_warning_ratio=0.75
        // + 1 T125 delivery.inventory_evidence_auto_release_enabled=false — the
        //   launch gate ships CONFIGURED on purpose so SettingsBootstrapService
        //   can never hydrate it from an env var (06 §8.9): opening it is a
        //   human decision made after reading captured evidence, not a deploy
        //   variable (DEPLOY_RUNBOOK §H)
        // + 3 T129 settlement rows (window, escalation threshold, and the
        //   auto-refund launch gate — the gate ships configured for the same
        //   reason the T125 one does, DEPLOY_RUNBOOK §I).
        // T76 hot/cold wallet addresses follow the auth.banned_countries
        // NONE-sentinel pattern: shipped configured with "NONE", treated as
        // skipped scope by ReconciliationService until production deploy
        // overrides them.
        var configured = await Context.Set<SystemSetting>()
            .Where(s => s.IsConfigured)
            .OrderBy(s => s.Key)
            .ToListAsync();

        var expectedConfiguredKeys = new[]
        {
            "auth.banned_countries",
            "auth.min_steam_account_age_days",
            // T148 — Ethereum's per-network rows ship with the T142 values.
            // T169a — deposit refund daily limit (100, owner decision 2026-10-21).
            "blockchain.ethereum.deposit_refund_daily_limit_usdt",
            "blockchain.ethereum.fee_cap_usd_per_transfer",
            "blockchain.ethereum.fee_cap_wait_alarm_minutes",
            "blockchain.ethereum.finality_stall_alarm_minutes",
            "blockchain.ethereum.fuel_wallet_eth_balance_minimum",
            "blockchain.ethereum.hot_wallet_eth_balance_minimum",
            "blockchain.ethereum.max_charged_gas_fee_usdt",
            // T149 — Ethereum's own minimum-refund multiplier (2.0).
            "blockchain.ethereum.min_refund_threshold_ratio",
            "blockchain.ethereum.payout_gas_fee_estimate_usdt",
            "blockchain.ethereum.refund_gas_fee_estimate_usdt",
            "blockchain.max_charged_gas_fee_usdt",
            "blockchain.payout_gas_fee_estimate_usdt",
            "blockchain.refund_gas_fee_estimate_usdt",
            "blockchain.sweep_trx_fallback_sun",
            "blockchain.transfer_retry_intervals_minutes",
            // T169a — deposit refund daily limit (100, owner decision 2026-10-21).
            "blockchain.tron.deposit_refund_daily_limit_usdt",
            // T169 — TRON's own minimum price (50, owner decision 2026-10-21).
            "blockchain.tron.min_transaction_amount_usdt",
            // T149 — TRON network fee line buffer (0.007) and fallback (3.00).
            "blockchain.tron.network_fee_buffer_ratio",
            "blockchain.tron.network_fee_fallback_usdt",
            "commission_rate",
            "delivery.inventory_evidence_auto_release_enabled",
            "dormant_account_min_age_days",
            "gas_fee_protection_ratio",
            "hot_wallet.monitor_cron",
            "hot_wallet.trx_balance_minimum",
            // T182 — the marketplace (06 §9.7), all shipped with a default.
            "marketplace.approval_timeout_minutes",
            "marketplace.background_inventory_reads_per_hour",
            "marketplace.buyer_ban_hours",
            "marketplace.buyer_open_order_limit",
            "marketplace.buyer_open_order_limit_new_account",
            "marketplace.buyer_pending_per_seller_limit",
            "marketplace.buyer_pending_per_seller_limit_new_account",
            "marketplace.buyer_preapproval_close_limit",
            "marketplace.buyer_preapproval_close_limit_new_account",
            "marketplace.buyer_unpaid_limit",
            "marketplace.buyer_unpaid_limit_new_account",
            "marketplace.delivery_timeout_minutes",
            "marketplace.enabled",
            "marketplace.ethereum.enabled",
            "marketplace.ethereum.payment_grace_minutes",
            "marketplace.failed_buy_attempt_limit",
            "marketplace.failed_buy_attempt_limit_new_account",
            "marketplace.high_volume_amount_usdt",
            "marketplace.high_volume_order_count",
            "marketplace.high_volume_period_hours",
            "marketplace.listing_expiry_notice_days",
            "marketplace.listing_lifetime_days",
            "marketplace.listing_limit",
            "marketplace.listing_limit_new_account",
            "marketplace.payment_timeout_minutes",
            "marketplace.payout_queue_close_usdt",
            "marketplace.payout_queue_reopen_ratio",
            "marketplace.payout_share_ratio",
            "marketplace.payout_wait_alarm_hours",
            "marketplace.price_above_ratio",
            "marketplace.price_below_ratio",
            "marketplace.refund_share_ratio",
            "marketplace.seller_ban_distinct_buyers",
            "marketplace.seller_ban_event_count",
            "marketplace.seller_ban_hours",
            "marketplace.seller_ban_window_days",
            "marketplace.seller_undelivered_limit",
            "marketplace.seller_undelivered_limit_new_account",
            "marketplace.steam_inventory_reads_per_minute",
            "marketplace.steam_price_enabled",
            "marketplace.tron.enabled",
            "marketplace.tron.order_cap",
            "marketplace.tron.payment_grace_minutes",
            "min_refund_threshold_ratio",
            // T172s — most visit steps written per UTC day (500 000).
            "monitoring.visit_event_daily_cap",
            "monitoring_post_cancel_24h_polling_seconds",
            "monitoring_post_cancel_30d_polling_seconds",
            "monitoring_post_cancel_7d_polling_seconds",
            "monitoring_stop_after_days",
            "multi_account.exchange_addresses",
            // 02 §14.2 — the non-delivery sanction ships with the owner-approved
            // defaults (30 days · flag on the 2nd event · suspend on the 3rd).
            "non_delivery_flag_count",
            "non_delivery_suspend_count",
            "non_delivery_window_days",
            "open_link_enabled",
            // T169 — the payout/refund launch gate ships CONFIGURED false for the
            // T125/T129 reason: it must not be flippable from a deploy variable.
            "outbound.auto_send_enabled",
            // T172a — the dispatcher's stop switch ships CONFIGURED false for the
            // same reason: it is turned on by an operator, never by a deploy variable.
            "outbound.dispatch_paused",
            // T129 — the settlement window ships with its documented default,
            // so a deploy that configures nothing is still protected. T172g:
            // 7 days (owner decision S3) — the trace settlement's two context-2
            // sightings, not a day of margin, now guard the payout.
            "payout_settlement_days",
            "platform.maintenance.active",
            "platform.maintenance.message",
            "platform.maintenance.planned_end",
            "platform.maintenance.type",
            "price_deviation_threshold",
            "reconciliation.schedule_cron",
            "reputation.min_account_age_days",
            "reputation.min_completed_transactions",
            "retention.batch_size_notification",
            "retention.batch_size_outbox",
            "retention.batch_size_user_login_log",
            "retention.external_idempotency_days",
            // T182 — unconverted orders and closed listings (365 days).
            "retention.marketplace_days",
            "retention.orphan_notification_days",
            "retention.outbox_message_days",
            "retention.processed_event_days",
            "retention.user_login_log_days",
            // T172s — how long site visits are kept (180 days).
            "retention.visit_days",
            // T129 — both ship CONFIGURED for the same reason the T125 gate
            // does: the auto-refund switch must not be flippable from a deploy
            // variable (06 §8.9), and the escalation threshold has a documented
            // default that needs no operator decision.
            "settlement.protection_overdue_hours",
            "settlement.reversal_auto_refund_enabled",
            "settlement.trace_read_interval_minutes",
            "settlement.unprotected_second_sighting_minutes",
            "settlement.unreadable_escalation_hours",
            "timeout_warning_ratio",
            "wallet.payout_address_cooldown_hours",
            "wallet.refund_address_cooldown_hours",
        };

        Assert.Equal(expectedConfiguredKeys, configured.Select(s => s.Key).ToArray());
        Assert.All(configured, s => Assert.False(string.IsNullOrEmpty(s.Value)));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemSettings_Mandatory_Parameters_Are_Unconfigured_And_Null()
    {
        // The remaining 19 rows have no default and must ship NULL +
        // IsConfigured = false so startup fail-fast (06 §8.9) refuses to
        // launch until an admin or env var provides values. WP4a flipped
        // price_deviation_threshold (21→20) and WP12 flipped
        // timeout_warning_ratio (20→19) from Unconfigured to a seeded default,
        // so neither is deploy-mandatory anymore.
        // The two platform wallet addresses used to sit here as NONE-sentinel
        // defaults (their dotted key could not bind to an env var); the
        // 2026-09-16 custody round moved them out of this table entirely and
        // into HOT_WALLET_ADDRESS / COLD_WALLET_ADDRESS, which have no dot.
        var unconfigured = await Context.Set<SystemSetting>()
            .Where(s => !s.IsConfigured)
            .ToListAsync();

        Assert.Equal(19, unconfigured.Count);
        Assert.All(unconfigured, s => Assert.Null(s.Value));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_SystemSettings_All_DataTypes_Are_Whitelisted()
    {
        // Regression guard for 06 §3.17 CHECK constraint: a typo in the seed
        // (e.g. "double") would fail the check on first insert but a stray
        // value could still slip in if the check were dropped.
        var allowed = new[] { "int", "decimal", "bool", "string" };
        var rows = await Context.Set<SystemSetting>().ToListAsync();
        Assert.All(rows, s => Assert.Contains(s.DataType, allowed));
    }
}
