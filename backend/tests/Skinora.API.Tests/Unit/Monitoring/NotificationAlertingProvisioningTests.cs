using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prometheus;
using Skinora.API.Monitoring;
using Skinora.API.Services.HotWallet;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Application.Transfers;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T165 — the Grafana side of the notification channels and money alarms:
/// every rule reads a series the backend really publishes, money rules carry
/// <c>category: money</c>, the policy routes that label first to a contact
/// point with BOTH Telegram and e-mail, and the message templates are plain
/// Grafana templates (the T16 Helm-style escaping printed them literally).
/// A rule naming a metric nobody exports never fires and never errors.
/// T172j — every text the operator reads is Turkish, every rule keeps its last
/// state on an evaluation error (one watchdog rule announces lasting
/// failures), and Grafana's own DatasourceError / DatasourceNoData alerts are
/// routed to the warning channel, never as a money alarm (routing simulated
/// from policies.yml).
/// </summary>
[Trait("Category", "Unit")]
[Collection(MoneyGauges.Name)]
public sealed class NotificationAlertingProvisioningTests
{
    /// <summary>Every rule that is about money (chain, sweep, payout, refund, wallet, fee).</summary>
    public static readonly string[] MoneyRules =
    [
        // T165
        "outbound-awaiting-approval",
        "hot-wallet-threshold-breached",
        "admin-money-alarm-raised",
        // T165 düzeltme turu — daily ledger reconciliation mismatch (05 §3.3)
        "reconciliation-mismatch",
        // existing chain / payment / wallet / fee rules
        "blockchain-sidecar-down",
        "ethereum-finalized-stalled",
        "ethereum-deposit-balance-mismatch",
        "ethereum-usdt-status",
        "ethereum-nonce-conflict",
        "ethereum-journal-behind-chain",
        "ethereum-journal-ack-ahead-of-chain",
        // T198 — the backend did not accept the report of an incoming transfer
        "ethereum-monitor-refused-events",
        "ethereum-monitor-scan-failing",
        "ethereum-webhook-signature-refused",
        "ethereum-transfer-status-unverified",
        "ethereum-gas-estimate-abnormal",
        "tron-api-errors-high",
        "tron-quota-rejections",
        "tron-quota-projection",
        "ethereum-deposit-native-eth",
        "ethereum-reconciliation-stale",
        "ethereum-transfer-wait",
        "ethereum-wallet-eth-low",
        "outbound-transfer-stuck",
        "ethereum-rpc-latency-high",
        "outbound-transfer-backlog",
        "reconciliation-network-failed",
        "gas-fee-fallback-charged",
        // T169a — refund held by the deposit refund daily limit (⚠ PARA;
        // classified when main was merged into T165)
        "deposit-refund-daily-limit-held",
        // T170 — per-network monitoring (group "Skinora Network Alerts")
        "blockchain-service-degraded",
        "tron-solid-block-stalled",
        "ethereum-rpc-provider-failing",
        "hot-wallet-monitor-stale",
        "tron-energy-delegation-stranded",
        // T172a doğrulama S4-4 — the dispatcher's stop switch left on (⚠ PARA;
        // classified when main (T165) was merged into T172a)
        "outbound-dispatch-paused",
        // T172b — the signer refused a deposit refund over its own 24 h cap
        // (⚠ PARA; classified when main T165 was merged into T172b)
        "tron-deposit-refund-limit-refused",
        "ethereum-deposit-refund-limit-refused",
        // T177 — a payout/refund held because its recipient is on the sanctions list (⚠ PARA)
        "outbound-destination-sanctioned",
        // T180 — Ethereum provider quota and the length of the ledger round (⚠ PARA)
        "ethereum-quota-projection",
        "ethereum-quota-rejections",
        "reconciliation-run-too-long",
        // T229 tur 1 bulgu 2 — a daily round that never ran
        "reconciliation-overdue",
        // T223 — the self-rescheduling jobs, the outbox and Hangfire's schedulers (⚠ PARA)
        "job-chain-stopped",
        "outbox-not-draining",
        "job-scheduler-stalled",
        // T226 — a recurring job Hangfire switched off after repeated errors (⚠ PARA)
        "recurring-job-closed",
        "restart-recovery-pending",
        // T220 — an incoming TRON transfer held until its event index is known (⚠ PARA)
        "tron-incoming-transfer-held",
    ];

    /// <summary>
    /// Every rule that is deliberately NOT a money alarm. Together with
    /// <see cref="MoneyRules"/> it must name every rule in rules.yml, so a rule
    /// arriving from another branch cannot skip the money/non-money decision
    /// (the T169a refund-limit rule merged in without its <c>category: money</c>).
    /// </summary>
    public static readonly string[] NonMoneyRules =
    [
        "backend-down",
        "high-error-rate-backend",
        "high-response-time-backend",
        "steam-sidecar-down",
        "steam-api-errors-high",
        "notification-channel-misconfigured",
        "notification-delivery-exhausted",
        "db-backup-full-stale",
        "db-backup-log-stale",
        "db-data-size-warning",
        "db-data-size-critical",
        "db-monitor-probe-failing",
        "steam-platform-session-down",
        "steam-platform-token-expiring",
        // T172j — the watchdogs of the other rules' evaluation (warning channel)
        WatchdogRule,
        UnavailableWatchdogRule,
        // T229 — a service the money rules read sends no metrics (warning channel)
        DataMissingWatchdogRule,
    ];

    /// <summary>T172j — the watchdog of some rules failing (Grafana's failure counter).</summary>
    public const string WatchdogRule = "grafana-rule-evaluation-failing";

    /// <summary>
    /// T172j doğrulama tur 3 — the watchdog of every rule failing (Prometheus down,
    /// Grafana's SQLite locked) or Grafana not scraped: the one rule that fires
    /// on its own evaluation error.
    /// </summary>
    public const string UnavailableWatchdogRule = "grafana-alerting-unavailable";

    /// <summary>T229 — the watchdog of the data itself: Prometheus cannot read a service the money rules depend on.</summary>
    public const string DataMissingWatchdogRule = "monitoring-data-missing";

    [Fact]
    public void EveryRule_IsClassified_AsMoneyOrNotMoney()
    {
        var all = Regex.Matches(Read("rules.yml"), @"\n      - uid: ([a-z0-9-]+)\n")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Empty(MoneyRules.Intersect(NonMoneyRules));
        Assert.Equal(all.ToHashSet(), MoneyRules.Concat(NonMoneyRules).ToHashSet());
        Assert.Equal(48, MoneyRules.Length);
    }

    [Theory]
    [MemberData(nameof(MoneyRuleIds))]
    public void MoneyRule_CarriesTheMoneyCategory(string uid)
    {
        Assert.Matches(@"\n        labels:\n          severity: (critical|warning)\n          category: money\n", RuleBlock(uid));
    }

    public static TheoryData<string> MoneyRuleIds()
    {
        var data = new TheoryData<string>();
        foreach (var uid in MoneyRules) data.Add(uid);
        return data;
    }

    [Fact]
    public void OnlyTheListedRules_AreMoneyRules()
    {
        // A new money rule must be added to MoneyRules (and so be tested), a
        // non-money rule must not quietly join the money contact point.
        var text = Read("rules.yml");
        var labelled = Regex.Matches(text, @"- uid: ([a-z0-9-]+)\n(?:(?!\n      - uid: ).)*?category: money", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Equal(MoneyRules.ToHashSet(), labelled);
    }

    [Fact]
    public void Policy_MoneyRoute_HasNoContinue_AndRepeatsEvery4h()
    {
        var routes = PolicyRoutes();
        var money = routes.Single(r => r.Receiver == "money-alarm");

        Assert.Equal(new[] { "category = money" }, money.Matchers);
        Assert.False(money.Continue);
        Assert.Contains("repeat_interval: 4h", money.Block);
    }

    /// <summary>
    /// T172m (backlog AlertNoiseTelegramVolume, ⚠ PARA) — owner's condition: a
    /// money alarm's FIRST notification is never silenced or delayed. One group
    /// per alert instance ('...') keeps every first notification at group_wait (a
    /// new instance never waits for another instance's group tick).
    /// group_interval is the longest a money event can wait inside an existing
    /// group (an instance that clears and fires again — a money alarm's labels do
    /// not tell a second payment from the first — is announced, or held until
    /// the repeat, at the group's next tick). A 30 m value was tried and reverted
    /// (T172m validation round 1, S2-1), so it is pinned to at most the pre-T172m
    /// 5 m. Also pinned: group_wait 10s, repeat 4h, no continue (another receiver
    /// would be a second copy, not a first), and no mute / active time interval
    /// anywhere in the policy tree.
    /// </summary>
    [Fact]
    public void Policy_MoneyRoute_OneGroupPerInstance_NewEventNotHeldLongerThanFiveMinutes()
    {
        var money = PolicyRoutes().Single(r => r.Receiver == "money-alarm");

        Assert.Matches(@"\n {8}group_by: \['\.\.\.'\]\n", money.Block);
        Assert.Equal(TimeSpan.FromSeconds(10), RouteDuration(money, "group_wait"));
        Assert.True(
            RouteDuration(money, "group_interval") <= TimeSpan.FromMinutes(5),
            "money route group_interval must stay <= 5m: a longer tick holds a new money event back (T172m S2-1)");
        Assert.Equal(TimeSpan.FromHours(4), RouteDuration(money, "repeat_interval"));
        Assert.False(money.Continue);

        var policies = Read("policies.yml");
        Assert.DoesNotContain("mute_time_intervals", policies);
        Assert.DoesNotContain("active_time_intervals", policies);

        // Only the money route changed: the DatasourceError route and the root
        // keep grouping by alert name (a Grafana lock produced many instances of
        // one generated alert; per-instance groups would multiply them).
        var datasource = PolicyRoutes().Single(r => r.Matchers.Any(m => m.Contains("DatasourceError")));
        Assert.DoesNotContain("group_by", datasource.Block);
        Assert.Contains("group_by: ['grafana_folder', 'alertname']", Read("policies.yml"));
    }

    private static TimeSpan RouteDuration(PolicyRoute route, string key)
    {
        var match = Regex.Match(route.Block, $@"\n {{8}}{key}: ([0-9smh]+)\b");
        Assert.True(match.Success, $"{route.Receiver} has no {key}");
        return Duration(match.Groups[1].Value);
    }

    // T172j — the routing itself, not the file layout: policies.yml is read
    // into its routes and every label set the rules can produce is routed the
    // way Grafana's Alertmanager does (first matching child; `continue` goes
    // on to the next; no match = the root receiver). Measured against the real
    // 11.3.0 Alertmanager in T172j_REPORT "Ölçüm" (same receivers).

    [Theory]
    [MemberData(nameof(MoneyRuleIds))]
    public void MoneyRule_IsRoutedOnlyToTheMoneyAlarm(string uid)
    {
        Assert.Equal(new[] { "money-alarm" }, Route(RuleLabels(uid)));
    }

    [Theory]
    [MemberData(nameof(NonMoneyRuleIds))]
    public void NonMoneyRule_NeverReachesTheMoneyAlarm(string uid)
    {
        var labels = RuleLabels(uid);
        var expected = labels["severity"] == "critical"
            ? new[] { "telegram-critical", "email-critical" }
            : new[] { "telegram-warning" };
        Assert.Equal(expected, Route(labels));
    }

    [Theory]
    [MemberData(nameof(AllRuleIds))]
    public void GrafanasEvaluationAlerts_GoToTheWarningChannel_NeverAsAMoneyAlarm(string uid)
    {
        // 12 Ara 2026: a money rule that could not be evaluated fired with its
        // own labels (category=money) and arrived as "PARA ALARMI". Grafana's
        // DatasourceError / DatasourceNoData alerts carry the rule's labels
        // plus alertname and rulename (measured on 11.3.0).
        foreach (var alertname in new[] { "DatasourceError", "DatasourceNoData" })
        {
            var labels = new Dictionary<string, string>(RuleLabels(uid))
            {
                ["rulename"] = RuleLabels(uid)["alertname"],
                ["alertname"] = alertname,
            };
            Assert.Equal(new[] { "telegram-warning" }, Route(labels));
        }
    }

    [Fact]
    public void Policy_EvaluationAlertRoute_MatchesOnlyGrafanasTwoAlertNames()
    {
        // A real rule never carries one of these names, so a real money alarm
        // can never take the warning route instead of money-alarm.
        var first = PolicyRoutes()[0];
        Assert.Equal("telegram-warning", first.Receiver);
        Assert.Equal(new[] { "alertname =~ \"DatasourceError|DatasourceNoData\"" }, first.Matchers);
        Assert.False(first.Continue);
        Assert.Equal("telegram-warning", RootReceiver());
    }

    [Theory]
    [MemberData(nameof(AllRuleIds))]
    public void EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheUnavailableWatchdog(string uid)
    {
        // T172j — execErrState was unset (Grafana's default: Alerting). A one-
        // minute lock of Grafana's SQLite fired nine money rules and resolved
        // them a minute later. KeepLast keeps the state (measured on 11.3.0:
        // "Alerting (Error, KeepLast)" / "Normal (Error, KeepLast)", no alert).
        // Doğrulama tur 3 bulgu 1a: the counter watchdog keeps its last state
        // too — firing on its own error, its Pending ran on into the true
        // evaluations its windows give after a lock, and a 3m20s lock of every
        // rule paged.
        var block = RuleBlock(uid);
        var expected = uid == UnavailableWatchdogRule ? "Alerting" : "KeepLast";
        Assert.Matches($@"\n {{8}}for: \S+\n {{8}}execErrState: {expected}\n", block);
        // T229 — no data: a money rule keeps its last state too (an open money
        // alarm is not "resolved" by a service that stopped answering), the
        // data watchdog counts it as missing. The others keep Grafana's default
        // (DatasourceNoData, warning channel).
        var noData = Regex.Match(block, @"\n {8}noDataState: (\S+)\n").Groups[1].Value;
        Assert.Equal(MoneyRules.Contains(uid) ? "KeepLast" : uid == DataMissingWatchdogRule ? "Alerting" : "", noData);
    }

    // ---- T229 (backlog GrafanaSqliteLockFalseMoneyAlert, ⚠ PARA) — no data is not "healthy" ----

    /// <summary>The scrape job that exports a money rule's series, by the series' prefix.</summary>
    private static readonly Dictionary<string, string> JobOfPrefix = new()
    {
        ["skinora_backend_"] = "skinora-backend",
        ["skinora_blockchain_"] = "skinora-blockchain-sidecar",
        ["skinora_ethereum_"] = "skinora-ethereum-sidecar",
    };

    /// <summary>The series each scrape job says its process start with (the default metrics of its client library).</summary>
    private static readonly Dictionary<string, string> ProcessStartOfJob = new()
    {
        ["skinora-backend"] = "process_start_time_seconds",
        ["skinora-blockchain-sidecar"] = "skinora_blockchain_process_start_time_seconds",
        ["skinora-ethereum-sidecar"] = "skinora_ethereum_process_start_time_seconds",
    };

    /// <summary>How long a service must have answered every scrape before "no such series" counts as healthy.</summary>
    private const string SteadyWindow = "3m";

    /// <summary>
    /// The shortest window the answers are counted in: two lost samples are allowed,
    /// and after Prometheus itself was away the count is reached only past
    /// <see cref="SteadyWindow"/> (one good scrape is not three good minutes).
    /// </summary>
    private const string ShortestCountedWindow = "4m";

    /// <summary>
    /// Scale-free rules: missing samples do not shrink the value (a ratio, a quantile, a maximum),
    /// so <see cref="ShortestCountedWindow"/> is enough for them.
    /// </summary>
    private static readonly string[] ScaleFreeRules =
    [
        "ethereum-rpc-provider-failing", // a ratio of two rates over the same window
        "ethereum-rpc-latency-high", // a quantile
        "job-scheduler-stalled", // the largest of the samples that are there
    ];

    /// <summary>
    /// Rules with no healthy value of their own: the service publishes the series as
    /// soon as it knows the value, so no series means "not known yet" (a restart).
    /// </summary>
    private static readonly string[] RulesWithoutADefault =
    [
        "blockchain-sidecar-down", // the scrape itself
        "ethereum-finalized-stalled",
        "tron-solid-block-stalled",
        "ethereum-journal-behind-chain",
        "ethereum-journal-ack-ahead-of-chain",
        "ethereum-wallet-eth-low",
        "ethereum-reconciliation-stale",
        "reconciliation-run-too-long",
        "blockchain-service-degraded",
    ];

    /// <summary>
    /// Rules without a healthy value that have one instance per label, with the series
    /// that lists the instances the service runs with. An instance not known yet beside
    /// one that is would be resolved (Grafana: MissingSeries), so each holds its last
    /// known value while it is listed.
    /// </summary>
    private static readonly Dictionary<string, string> InstanceListOfRule = new()
    {
        ["blockchain-service-degraded"] = PlatformHealthMetrics.BlockchainServiceProbed.Name,
        ["ethereum-wallet-eth-low"] = "skinora_ethereum_wallet_eth_floor",
    };

    private static TimeSpan ScrapeInterval() =>
        Duration(Regex.Match(ReadRepo("infra", "prometheus", "prometheus.yml"), @"\n {2}scrape_interval: ([0-9smh]+)\n").Groups[1].Value);

    /// <summary>The scrapes that must have been answered in the window: all but two of the shortest one, 95% of a longer one.</summary>
    private static int AnswersIn(string window)
    {
        var scrapes = Duration(window) / ScrapeInterval();
        return window == ShortestCountedWindow ? (int)scrapes - 2 : (int)Math.Ceiling(0.95 * scrapes);
    }

    /// <summary>
    /// The service answered every scrape for three minutes, answered enough of them in the
    /// window, and its process is that old: a quick restart misses no scrape, and what the new
    /// process has not published yet would count as healthy (tur 2 bulgu 2).
    /// </summary>
    private static string Readable(string job, string window) =>
        $"(min_over_time(up{{job=\"{job}\"}}[{SteadyWindow}]) == 1 and sum_over_time(up{{job=\"{job}\"}}[{window}]) >= {AnswersIn(window)}"
        + $" and time() - {ProcessStartOfJob[job]}{{job=\"{job}\"}} > {Duration(SteadyWindow).TotalSeconds})";

    /// <summary>
    /// The instances seen while the value itself has none (a ratio of 0/0, a series the restarted
    /// service has not made yet): they read healthy, or the carry below would bring back their
    /// last bad answer for a day (tur 2 bulgu 3).
    /// </summary>
    private static string KnownInstances(string value)
    {
        var aggregation = Regex.Match(value, @"\b(sum|max) by \(([a-z_, ]+)\)");
        var metric = Regex.Match(value, @"\bskinora_\w+");
        Assert.True(aggregation.Success && metric.Success, $"no instance to keep: {value}");
        return $"0 * last_over_time(({aggregation.Value} ({metric.Value}))[1d:1m])";
    }

    /// <summary>
    /// The value an outage may carry on: one that had already lasted the rule's `for` — a
    /// pending alarm is not started by it — and, for a window, one that outlived the window.
    /// </summary>
    private static string CarriedAnswer(string uid, string answer, string window)
    {
        var pending = Duration(Regex.Match(RuleBlock(uid), @"\n {8}for: ([0-9smh]+)\n").Groups[1].Value);
        if (pending == TimeSpan.Zero) return $"({answer})";
        var minute = TimeSpan.FromMinutes(1);
        var held = new[] { pending - minute, Duration(window) + minute }.Max();
        return $"(min_over_time(({answer})[{held.TotalMinutes}m:1m]) and ({answer}))";
    }

    /// <summary>
    /// The windows of the functions whose value changes while samples are missing:
    /// every range function but <c>last_over_time</c> (and the scrape's own).
    /// </summary>
    private static List<string> LossyWindows(string expression) =>
        Regex.Matches(expression, @"\b(rate|irate|increase|delta|idelta|deriv|changes|resets|predict_linear|holt_winters|[a-z]+_over_time)\(([^()]*)\[([0-9smhdw]+)(:[0-9smhdw]*)?\]")
            .Where(m => m.Groups[1].Value != "last_over_time" && !m.Groups[2].Value.StartsWith("up{", StringComparison.Ordinal))
            .Select(m => m.Groups[3].Value)
            .Distinct()
            .ToList();

    /// <summary>What is left outside every parenthesis: empty or one aggregation, so `or` / `and` / `>` after it apply to all of it.</summary>
    private static string OutsideParentheses(string expression)
    {
        for (string previous = ""; previous != expression;)
        {
            previous = expression;
            expression = Regex.Replace(expression, @"\([^()]*\)", "");
        }
        return expression.Trim();
    }

    private static string Expression(string uid) =>
        Regex.Match(RuleBlock(uid), @"\n {14}expr: ([^|\n][^\n]*)\n").Groups[1].Value;

    /// <summary>The one scrape job a money rule reads. Two would lose half of its instances when one service stops.</summary>
    private static string JobReadBy(string uid)
    {
        var expression = Expression(uid);
        var jobs = Regex.Matches(expression, @"\bskinora_[a-z]+_")
            .Select(m => JobOfPrefix.TryGetValue(m.Value, out var job) ? job : $"unknown prefix {m.Value}")
            .Concat(Regex.Matches(expression, @"\bup\{job=""([^""]+)""\}").Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();
        Assert.True(jobs.Count == 1, $"{uid} reads {jobs.Count} scrape jobs ({string.Join(", ", jobs)})");
        return jobs[0];
    }

    /// <summary>
    /// `X or vector(0)` read a service that does not answer as "healthy": the
    /// series go, the 0 stays, and an open money alarm was sent as "ÇÖZÜLDÜ"
    /// (measured on 11.3.0, T229B_REPORT). The healthy value is allowed only
    /// while that service is readable; otherwise the query is empty and
    /// noDataState: KeepLast holds the state.
    /// Tur 1 bulgu 1 — the value itself lies too when it is summed over a window:
    /// with samples missing it sinks under the threshold although the series is
    /// still there. So a value under the threshold needs a readable window as
    /// well, and one above it is never held back.
    /// Tur 2 bulgu 2 and 3 — nor is a service that started a moment ago healthy, and what an
    /// outage carries on may keep an open alarm open but never start one.
    /// The four shapes are explained at the top of rules.yml.
    /// </summary>
    [Theory]
    [MemberData(nameof(MoneyRuleIds))]
    public void MoneyRule_IsHealthyOnlyOnDataItCouldRead(string uid)
    {
        var expression = Expression(uid);
        var block = RuleBlock(uid);
        var job = JobReadBy(uid);
        var windows = LossyWindows(expression);
        var eachInstanceOnItsOwn = false;

        if (RulesWithoutADefault.Contains(uid))
        {
            Assert.DoesNotContain("vector(", expression);
            Assert.Empty(windows);
            Assert.Equal(expression.Contains(" by (", StringComparison.Ordinal), InstanceListOfRule.ContainsKey(uid));
            if (InstanceListOfRule.TryGetValue(uid, out var listed))
            {
                // Every value is the last one known, and only for what the running service lists.
                Assert.Equal(1, Regex.Matches(expression, @"\bskinora_\w+\[1d\]").Count);
                Assert.Equal(1, Regex.Matches(expression, $@"\b{listed}\b(?!\[)").Count);
                Assert.Equal(2, Regex.Matches(expression, @"\bskinora_\w+").Count);
                Assert.DoesNotContain(" or ", expression);
            }
        }
        else if (windows.Count == 0)
        {
            var parts = Regex.Match(expression, @"^(.+) or (vector\([0-9e]+\)) and on\(\) (\(min_over_time.+)$");
            Assert.True(parts.Success, $"{uid}: {expression}");
            Assert.Equal(Readable(job, ShortestCountedWindow), parts.Groups[3].Value);
            Assert.Matches(@"^(\w+( by)?)?$", OutsideParentheses(parts.Groups[1].Value.Split(" > max(")[0]));
        }
        else
        {
            var threshold = Regex.Match(block, @"type: gt\s+params: \[([0-9.]+)\]").Groups[1].Value;
            Assert.True(threshold.Length > 0, $"{uid}: only an alarm above its threshold is safe against a shrinking value");
            var value = Regex.Match(expression, $@"^(.+?) > {Regex.Escape(threshold)} or \(").Groups[1].Value;
            Assert.True(value.Length > 0, $"{uid}: a value above the threshold must not wait for the window: {expression}");
            Assert.Matches(@"^(\w+( by)?)?$", OutsideParentheses(value));

            var window = ScaleFreeRules.Contains(uid) ? ShortestCountedWindow : windows.MaxBy(Duration)!;
            var readable = Readable(job, window);
            // One instance, unless the outermost aggregation keeps labels.
            eachInstanceOnItsOwn = !Regex.IsMatch(value, @"^\(*(sum|max|min|histogram_quantile)\(");
            // KeepLast holds a rule only when nothing comes back: an instance
            // that is silent beside another keeps its last answer in the query.
            var answer = eachInstanceOnItsOwn
                ? $"{value} > {threshold} or ({value} >= 0 or {KnownInstances(value)} or vector(0)) and on() {readable}"
                : "";
            Assert.Equal(
                eachInstanceOnItsOwn
                    ? $"{answer} or last_over_time({CarriedAnswer(uid, answer, windows.MaxBy(Duration)!)}[1d:1m]) unless on() {readable}"
                    : $"{value} > {threshold} or ({value} or vector(0)) and on() {readable}",
                expression);
        }

        Assert.Matches(@"type: threshold\s+expression: A\n", block);
    }

    /// <summary>
    /// The process start the rules read is really exported: with the name wrong no money rule
    /// would ever be healthy. (The services' own are checked in their alertRuleWiring tests.)
    /// </summary>
    [Fact]
    public async Task ProcessStart_IsExportedByTheBackend()
    {
        using var stream = new MemoryStream();
        await Metrics.DefaultRegistry.CollectAndExportAsTextAsync(stream);
        Assert.Matches(
            $@"(?m)^{ProcessStartOfJob["skinora-backend"]} [1-9]",
            System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>The class the test above looks for is the one it was written for: these rules sum over a window.</summary>
    [Fact]
    public void RulesThatSumOverAWindow_AreTheKnownOnes()
    {
        Assert.Equal(
            new[]
            {
                "ethereum-deposit-balance-mismatch", "ethereum-deposit-native-eth", "ethereum-deposit-refund-limit-refused",
                "ethereum-gas-estimate-abnormal", "ethereum-monitor-scan-failing", "ethereum-quota-projection",
                "ethereum-quota-rejections", "ethereum-rpc-latency-high", "ethereum-rpc-provider-failing",
                "ethereum-transfer-status-unverified", "ethereum-webhook-signature-refused", "gas-fee-fallback-charged",
                "job-scheduler-stalled", "tron-api-errors-high", "tron-deposit-refund-limit-refused",
                "tron-energy-delegation-stranded", "tron-incoming-transfer-held", "tron-quota-projection", "tron-quota-rejections",
            },
            MoneyRules.Where(uid => LossyWindows(Expression(uid)).Count > 0).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// What KeepLast hides, this rule says: every service a money rule reads is
    /// watched, under the same window the money rules use, on the warning
    /// channel. A short outage (a restart, one lost scrape) sends nothing.
    /// </summary>
    [Fact]
    public void DataMissingWatchdog_CoversEveryServiceTheMoneyRulesRead_AfterTheOwnersSixMinutes()
    {
        var block = RuleBlock(DataMissingWatchdogRule);
        var expression = Expression(DataMissingWatchdogRule);

        foreach (var job in MoneyRules.Select(JobReadBy).Distinct())
        {
            // Scrapes that fail, and a job that is gone from prometheus.yml.
            Assert.Contains(
                $"min_over_time(up{{job=\"{job}\"}}[{SteadyWindow}]) * (sum_over_time(up{{job=\"{job}\"}}[{ShortestCountedWindow}]) >= bool {AnswersIn(ShortestCountedWindow)}) < bool 1",
                expression);
            Assert.Contains($"absent_over_time(up{{job=\"{job}\"}}[{SteadyWindow}])", expression);
        }
        // The Ethereum service is optional (compose profile): watched once the
        // backend probes it.
        Assert.EndsWith(
            $" and on() last_over_time({PlatformHealthMetrics.BlockchainServiceDegraded.Name}{{network=\"ETHEREUM\"}}[1d])",
            expression);

        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Equal(new[] { "telegram-warning" }, Route(RuleLabels(DataMissingWatchdogRule)));
        Assert.Equal("İzleme Verisi Gelmiyor", RuleLabels(DataMissingWatchdogRule)["alertname"]);
        Assert.Contains("{{ .Labels.job }}", Regex.Match(block, @"\n {10}summary: ([^\n]+)\n").Groups[1].Value);
        Assert.Contains("DEPLOY_RUNBOOK §P.4", block);

        // One lost scrape keeps the value at 1 for the window, so an outage
        // shorter than `for` − window never pages.
        var group = GroupIntervalOf(Read("rules.yml"), DataMissingWatchdogRule);
        var pending = PendingSpan(block, group);
        var window = Duration(SteadyWindow);
        Assert.True(pending - window >= OwnersUnbrokenFailure, $"an outage of {pending - window} pages");
        var groupWait = Duration(Regex.Match(Read("policies.yml"), @"\n {4}group_wait: ([0-9smh]+)\n").Groups[1].Value);
        Assert.True(
            TimeSpan.FromSeconds(15) + group + pending + groupWait <= LongestDelayOfALastingFailure,
            "a lasting outage is heard too late");
    }

    [Fact]
    public void Watchdog_ReadsGrafanasEvaluationFailures_FromTheScrapedGrafana_OnTheWarningChannel()
    {
        var block = RuleBlock(WatchdogRule);
        // The windows and `for` are checked against the group intervals and
        // the owner's numbers in Watchdogs_PageOnlyOnAboutSixMinutesOfFailure_WithinTheirLongestDelay.
        // A failure in every half minute of the outer window.
        Assert.Matches(
            @"\n {14}expr: min_over_time\(\(\(sum\(increase\(grafana_alerting_rule_evaluation_failures_total\{job=""skinora-grafana""\}\[[0-9smh]+\]\)\) or vector\(0\)\) > bool 0\)\[[0-9smh]+:[0-9smh]+\]\)\n",
            block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Contains("severity: warning", block);
        Assert.DoesNotContain("category: money", block);
        Assert.Equal(new[] { "telegram-warning" }, Route(RuleLabels(WatchdogRule)));

        // Prometheus scrapes Grafana under that job name.
        var prometheus = ReadRepo("infra", "prometheus", "prometheus.yml");
        Assert.Matches(
            @"- job_name: 'skinora-grafana'\n\s+metrics_path: /metrics\n\s+static_configs:\n\s+- targets: \['skinora-grafana:3000'\]",
            prometheus);
    }

    [Fact]
    public void UnavailableWatchdog_ReadsGrafanasScrape_WithNoWindow_OnTheWarningChannel()
    {
        var block = RuleBlock(UnavailableWatchdogRule);
        // Doğrulama tur 2 bulgu 6: Grafana not scraped — `up` 0 or no series —
        // reads 1 (the counter would read a silent 0). No range and no
        // subquery (tur 3 bulgu 1a): after a lock the rule is Normal at its
        // next evaluation, so only its own error of `for` pages.
        Assert.Matches(
            @"\n {14}expr: \(max\(up\{job=""skinora-grafana""\}\) or vector\(0\)\) < bool 1\n",
            block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Contains("severity: warning", block);
        Assert.DoesNotContain("category: money", block);
        Assert.Equal(new[] { "telegram-warning" }, Route(RuleLabels(UnavailableWatchdogRule)));
    }

    /// <summary>Grafana 11.3's [unified_alerting] evaluation_timeout (default; docker-compose does not set it).</summary>
    private static readonly TimeSpan GrafanaEvaluationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Owner, 2026-12-13 (doğrulama tur 2 and tur 3 bulgu 1a): warn only when the failures go on for about 6 minutes without a break.</summary>
    private static readonly TimeSpan OwnersUnbrokenFailure = TimeSpan.FromMinutes(6);

    /// <summary>
    /// The counter watchdog's half-minute grid: the shortest failure that can
    /// page at the luckiest alignment is the owner's 6 minutes less one step
    /// (5m30s; tur 3 measured: 6 minutes did not page, it takes about 6.5–7.5).
    /// </summary>
    private static readonly TimeSpan LargestOuterStep = TimeSpan.FromSeconds(30);

    /// <summary>Owner, 2026-12-13: a lasting failure of a few rules may be heard after up to about 10 minutes (documented 9–11).</summary>
    private static readonly TimeSpan LongestDelayOfALastingFailure = TimeSpan.FromMinutes(11);

    /// <summary>Owner, 2026-12-13 (tur 3 bulgu 1a): Prometheus down is heard after about 6.5 minutes instead of 3.5.</summary>
    private static readonly TimeSpan LongestDelayWhenEveryRuleFails = TimeSpan.FromSeconds(450);

    [Fact]
    public void Watchdogs_PageOnlyOnAboutSixMinutesOfFailure_WithinTheirLongestDelay()
    {
        // T172j doğrulama tur 1 S3 (⚠ PARA): a [2m] window missed a lasting
        // failure of the 2-minute group (the watchdog read 0 for 9 minutes and
        // sent "ÇÖZÜLDÜ" meanwhile). Tur 2 bulgu 1: increase(…[5m]) + for 5m
        // in the 2-minute group paged on an 80 s and a 110 s lock. Tur 3 bulgu
        // 1a: a 3m20s lock of every rule paged (own error + `for` 3m); bulgu
        // 4: nothing bounded the delay. Measured on 11.3.0, T172j_REPORT
        // "Doğrulama turları".
        var rules = Read("rules.yml");
        var slowestGroup = Regex.Matches(rules, @"\n {4}interval: ([0-9smh]+)\n")
            .Select(m => Duration(m.Groups[1].Value))
            .Max();

        var prometheus = ReadRepo("infra", "prometheus", "prometheus.yml");
        var job = Regex.Match(prometheus, @"\n  - job_name: 'skinora-grafana'\n((?: {4}[^\n]*\n)+)").Groups[1].Value;
        Assert.NotEmpty(job);
        var jobInterval = Regex.Match(job, @"(?m)^ {4}scrape_interval: ([0-9smh]+)$");
        var scrape = Duration(jobInterval.Success
            ? jobInterval.Groups[1].Value
            : Regex.Match(prometheus, @"\nglobal:\n(?: {2}[^\n]*\n)*? {2}scrape_interval: ([0-9smh]+)\n").Groups[1].Value);

        // Both watchdogs are routed through the root policy (warning channel).
        var groupWait = Duration(Regex.Match(Read("policies.yml"), @"\n {4}group_wait: ([0-9smh]+)\n").Groups[1].Value);
        Assert.True(slowestGroup > TimeSpan.Zero && scrape > TimeSpan.Zero && groupWait > TimeSpan.Zero);

        // --- grafana-rule-evaluation-failing: the counter (KeepLast) ---
        var block = RuleBlock(WatchdogRule);
        var group = GroupIntervalOf(rules, WatchdogRule);
        var inner = Duration(Regex.Match(block, @"grafana_alerting_rule_evaluation_failures_total\{[^}]*\}\[([0-9smh]+)\]").Groups[1].Value);
        var outerMatch = Regex.Match(block, @"\)\[([0-9smh]+):([0-9smh]+)\]\)\n");
        var outer = Duration(outerMatch.Groups[1].Value);
        var step = Duration(outerMatch.Groups[2].Value);
        var pendingSpan = PendingSpan(block, group);
        Assert.True(inner > TimeSpan.Zero && outer > TimeSpan.Zero && step > TimeSpan.Zero);

        // (1) A lasting failure is above 0 at every step of the inner window:
        // a failing rule of the slowest group adds a failure at most one group
        // interval + the evaluation timeout after the previous one, and it is
        // seen from the first scrape after it.
        Assert.True(
            inner >= slowestGroup + GrafanaEvaluationTimeout + scrape,
            $"inner window {inner} < slowest group {slowestGroup} + evaluation timeout {GrafanaEvaluationTimeout} + scrape {scrape}");

        // (2) The outer window is sampled at least every half minute.
        Assert.True(step <= LargestOuterStep, $"outer step {step} > {LargestOuterStep}");

        // (3) About 6 minutes of failure before a page. One failure keeps the
        // inner window above 0 for less than failure + inner, so its true
        // evaluations span less than failure + inner − outer + step; `for`
        // spans pendingSpan. The rule keeps its last state on its own error
        // (KeepLast), so nothing else adds to its Pending.
        var shortest = outer - inner - step + pendingSpan;
        Assert.True(
            shortest >= OwnersUnbrokenFailure - LargestOuterStep,
            $"a {shortest} failure can page (outer {outer} − inner {inner} − step {step} + for {pendingSpan})");

        // (4) The longest delay from the first failure to the message: seen at
        // the next scrape, the outer window filled, the next tick, `for`, the
        // policy's group_wait.
        var longest = scrape + outer + group + pendingSpan + groupWait;
        Assert.True(
            longest <= LongestDelayOfALastingFailure,
            $"a lasting failure is heard after up to {longest} (scrape {scrape} + outer {outer} + tick {group} + for {pendingSpan} + group_wait {groupWait})");

        // --- grafana-alerting-unavailable: own error or Grafana not scraped (Alerting) ---
        var unavailable = RuleBlock(UnavailableWatchdogRule);
        var unavailableGroup = GroupIntervalOf(rules, UnavailableWatchdogRule);
        var unavailableSpan = PendingSpan(unavailable, unavailableGroup);

        // (5) Its own error pages only after `for`: a lock of every rule (or
        // Prometheus down) must outlast it — the rule reads no window, so it is
        // Normal at the first evaluation after the lock.
        Assert.True(
            unavailableSpan >= OwnersUnbrokenFailure,
            $"a lock of every rule pages after {unavailableSpan} < {OwnersUnbrokenFailure}");

        // (6) The longest delay: the next tick, `for`, group_wait.
        var unavailableLongest = unavailableGroup + unavailableSpan + groupWait;
        Assert.True(
            unavailableLongest <= LongestDelayWhenEveryRuleFails,
            $"every rule failing is heard after up to {unavailableLongest} (tick {unavailableGroup} + for {unavailableSpan} + group_wait {groupWait})");
    }

    /// <summary>The interval of the group a rule is in (the last group header before it).</summary>
    private static TimeSpan GroupIntervalOf(string rules, string uid)
    {
        var at = rules.IndexOf($"- uid: {uid}\n", StringComparison.Ordinal);
        Assert.True(at > 0, $"{uid} not found");
        return Duration(Regex.Matches(rules[..at], @"\n {4}interval: ([0-9smh]+)\n").Last().Groups[1].Value);
    }

    /// <summary>`for` rounded up to the group's evaluations: the span from the first to the firing evaluation.</summary>
    private static TimeSpan PendingSpan(string block, TimeSpan group)
    {
        var pending = Duration(Regex.Match(block, @"\n {8}for: ([0-9smh]+)\n").Groups[1].Value);
        Assert.True(pending > TimeSpan.Zero && group > TimeSpan.Zero);
        return TimeSpan.FromTicks((long)Math.Ceiling((double)pending.Ticks / group.Ticks) * group.Ticks);
    }

    private static TimeSpan Duration(string text)
    {
        var parts = Regex.Matches(text, @"(\d+)(ms|s|m|h)");
        Assert.True(parts.Count > 0 && string.Concat(parts.Select(p => p.Value)) == text, $"unsupported duration '{text}'");
        return parts.Aggregate(TimeSpan.Zero, (sum, p) => sum + (p.Groups[2].Value switch
        {
            "ms" => TimeSpan.FromMilliseconds(int.Parse(p.Groups[1].Value)),
            "s" => TimeSpan.FromSeconds(int.Parse(p.Groups[1].Value)),
            "m" => TimeSpan.FromMinutes(int.Parse(p.Groups[1].Value)),
            _ => TimeSpan.FromHours(int.Parse(p.Groups[1].Value)),
        }));
    }

    [Fact]
    public void Templates_EveryNamedTemplateCalled_IsDefined_AndHasNoDollarSign()
    {
        var templates = Read("templates.yml");
        var contactPoints = Read("contactpoints.yml");
        var defined = Regex.Matches(templates, @"\{\{ define ""([a-z.]+)"" -?\}\}").Select(m => m.Groups[1].Value).ToHashSet();
        var called = Regex.Matches(templates + contactPoints, @"\{\{ template ""([a-z.]+)"" \. \}\}").Select(m => m.Groups[1].Value).ToHashSet();

        Assert.NotEmpty(called);
        Assert.Subset(defined, called);
        // Grafana's provisioning interpolates $NAME in every provisioning file
        // and the render step substitutes only contactpoints.yml.
        Assert.DoesNotContain("$", templates);
    }

    [Fact]
    public void ContactPoints_EveryReceiverSpeaksTurkish()
    {
        var text = Read("contactpoints.yml");
        var receivers = Regex.Split(text, @"\n      - uid: ").Skip(1).ToList();
        Assert.Equal(5, receivers.Count);

        // T172j doğrulama S4-4: every receiver calls ITS template — a money
        // alarm sent through the warning template arrived as "⚠️ UYARI".
        var expectedTemplate = new Dictionary<string, string>
        {
            ["telegram-critical-1"] = "skinora.telegram.critical",
            ["email-critical-1"] = "skinora.email.body",
            ["telegram-warning-1"] = "skinora.telegram.warning",
            ["money-alarm-telegram"] = "skinora.telegram.money",
            ["money-alarm-email"] = "skinora.email.body",
        };
        Assert.Equal(expectedTemplate.Keys.ToHashSet(), receivers.Select(r => r[..r.IndexOf('\n')]).ToHashSet());
        foreach (var receiver in receivers)
        {
            var uid = receiver[..receiver.IndexOf('\n')];
            Assert.Matches($@"\n {{10}}message: '\{{\{{ template ""{Regex.Escape(expectedTemplate[uid])}"" \. \}}\}}'\n", receiver);
            if (receiver.Contains("type: telegram"))
            {
                Assert.StartsWith("skinora.telegram.", expectedTemplate[uid]);
            }
            else
            {
                Assert.Contains("type: email", receiver);
                Assert.Matches(@"\n {10}subject: >-\n {12}\{\{ if \.Alerts\.Firing \}\}\[Skinora\] [^\n]*\{\{ else \}\}\[Skinora\] [^\n]* çözüldü\{\{ end \}\}\n", receiver);
            }
        }
        Assert.Contains("{{ if .Alerts.Firing }}[Skinora] KRİTİK ALARM ({{ len .Alerts.Firing }}){{ else }}[Skinora] Kritik alarm çözüldü{{ end }}", text);
        Assert.Contains("{{ if .Alerts.Firing }}[Skinora] PARA ALARMI ({{ len .Alerts.Firing }}){{ else }}[Skinora] Para alarmı çözüldü{{ end }}", text);

        // Each Telegram template carries its own Turkish header; the resolved
        // block and the line format (alert name — summary) are shared.
        var templates = Read("templates.yml");
        foreach (var (name, header) in new[]
        {
            ("skinora.telegram.critical", "🔴 KRİTİK ALARM ({{ len .Alerts.Firing }})"),
            ("skinora.telegram.warning", "⚠️ UYARI ({{ len .Alerts.Firing }})"),
            ("skinora.telegram.money", "💰 PARA ALARMI ({{ len .Alerts.Firing }})"),
            ("skinora.telegram.lines", "✅ ÇÖZÜLDÜ ({{ len .Alerts.Resolved }})"),
        })
        {
            Assert.Contains(header, TemplateDefinition(templates, name));
        }
        foreach (var name in new[] { "skinora.telegram.critical", "skinora.telegram.warning", "skinora.telegram.money" })
        {
            Assert.Contains("{{ template \"skinora.telegram.lines\" . }}", TemplateDefinition(templates, name));
        }
        Assert.Contains(
            "• [{{ template \"skinora.severity\" . }}] {{ .Labels.alertname }} — {{ .Annotations.summary }}",
            TemplateDefinition(templates, "skinora.telegram.line"));
        Assert.Contains("{{ range .Alerts.Firing }}{{ template \"skinora.telegram.line\" . }}", TemplateDefinition(templates, "skinora.telegram.lines"));
        Assert.Contains("{{ range .Alerts.Resolved }}{{ template \"skinora.telegram.line\" . }}", TemplateDefinition(templates, "skinora.telegram.lines"));
        var severity = TemplateDefinition(templates, "skinora.severity");
        Assert.Contains("\"critical\" }}KRİTİK", severity);
        Assert.Contains("\"warning\" }}UYARI", severity);

        // Doğrulama tur 2 bulgu 5: Grafana's own evaluation alerts carry the
        // [İZLEME] mark (not a severity) — on Telegram and in the e-mail.
        const string indent = "\n      ";
        var line = TemplateDefinition(templates, "skinora.telegram.line");
        Assert.Contains(
            "{{ if eq .Labels.alertname \"DatasourceError\" \"DatasourceNoData\" -}}" + indent + "• [İZLEME] {{ .Labels.rulename }}",
            line);
        var emailAlert = TemplateDefinition(templates, "skinora.email.alert");
        Assert.Contains(
            "{{ if eq .Labels.alertname \"DatasourceError\" \"DatasourceNoData\" -}}" + indent + "{{ template \"skinora.telegram.line\" . }}",
            emailAlert);
        // Bulgu 2: a resolved alert prints "Çözüldü" only — Grafana sets a
        // resolved instance's StartsAt to the resolve moment (measured), so
        // "Başladı" is printed for a firing alert only.
        Assert.Contains(
            "{{ if eq .Status \"resolved\" }}Çözüldü: {{ .EndsAt.UTC.Format \"2006-01-02 15:04\" }} UTC" + indent
            + "{{ else }}Başladı: {{ .StartsAt.UTC.Format \"2006-01-02 15:04\" }} UTC" + indent + "{{ end -}}",
            emailAlert);
        Assert.Single(Regex.Matches(emailAlert, "Başladı"));
        Assert.Single(Regex.Matches(emailAlert, "Çözüldü"));
        // Doğrulama tur 4 bulgu 4: the e-mail body's labels are pinned too —
        // "Özet:" → "Summary:" stayed green before.
        Assert.Contains(indent + "[{{ template \"skinora.severity\" . }}] {{ .Labels.alertname }}" + indent + "Özet: {{ .Annotations.summary }}" + indent, emailAlert);
        Assert.Contains("{{ if .Annotations.description }}Açıklama: {{ .Annotations.description }}" + indent, emailAlert);
        var emailBody = TemplateDefinition(templates, "skinora.email.body");
        Assert.Contains("{{ if .Alerts.Firing -}}" + indent + "SÜREN ({{ len .Alerts.Firing }})" + indent, emailBody);
        Assert.Contains("{{- if .Alerts.Resolved -}}" + indent + "ÇÖZÜLEN ({{ len .Alerts.Resolved }})" + indent, emailBody);
        // The English headers of T165 (and Grafana's default e-mail list).
        foreach (var english in new[] { "FIRING", "RESOLVED", "WARNING", "alert(s)" })
        {
            Assert.DoesNotContain(english, text[text.IndexOf("contactPoints:", StringComparison.Ordinal)..]);
            Assert.DoesNotContain(english, Read("templates.yml")[Read("templates.yml").IndexOf("templates:", StringComparison.Ordinal)..]);
        }
    }

    [Theory]
    [MemberData(nameof(AllRuleIds))]
    public void RuleTexts_AreTurkish_AndSafeForTelegramHtml(string uid)
    {
        var block = RuleBlock(uid);
        var title = Regex.Match(block, @"\n {8}title: ([^\n]+)\n").Groups[1].Value;
        var summary = Regex.Match(block, @"\n {10}summary: ([^\n]+)\n").Groups[1].Value;
        var description = Regex.Match(block, @"\n {10}description: (?:>-\n((?: {12}[^\n]*\n)+)|([^\n]+)\n)").Value;
        Assert.False(string.IsNullOrWhiteSpace(title), $"{uid}: no title");
        Assert.False(string.IsNullOrWhiteSpace(summary), $"{uid}: no summary");
        Assert.False(string.IsNullOrWhiteSpace(description), $"{uid}: no description");

        // Telegram is sent with parse mode HTML: the message prints the title
        // (alert name) and the summary.
        Assert.DoesNotMatch("[<>&]", title + summary);

        // English sentences left over (T16–T172h texts were English). Quoted
        // text is a log line or a screen name and stays as written.
        foreach (var text in new[] { title, summary, description })
        {
            var prose = Regex.Replace(text, "\"[^\"]*\"", "");
            Assert.DoesNotMatch(EnglishWords, prose);
        }
    }

    // Doğrulama tur 2 bulgu 5: case-insensitive — "Ledger Does Not Match The
    // Chain" passed the case-sensitive pattern. Culture-invariant, so the
    // Turkish dotted/dotless i does not decide a match.
    private static readonly Regex EnglishWords = new(
        @"\b(the|is|are|was|were|has|have|will|when|while|which|this|that|and|not|nothing|every|from|into|its|been|could|cannot|does|than|after|before|until|there)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static TheoryData<string> NonMoneyRuleIds()
    {
        var data = new TheoryData<string>();
        foreach (var uid in NonMoneyRules) data.Add(uid);
        return data;
    }

    public static TheoryData<string> AllRuleIds()
    {
        var data = new TheoryData<string>();
        foreach (var uid in MoneyRules.Concat(NonMoneyRules)) data.Add(uid);
        return data;
    }

    private sealed record PolicyRoute(string Receiver, string[] Matchers, bool Continue, string Block);

    private static List<PolicyRoute> PolicyRoutes()
    {
        var text = Read("policies.yml");
        var routes = text[(text.IndexOf("    routes:\n", StringComparison.Ordinal) + "    routes:\n".Length)..];
        return Regex.Split(routes, @"\n(?=      - receiver: )")
            .Select(block => block.TrimStart('\n'))
            .Where(block => block.StartsWith("      - receiver: ", StringComparison.Ordinal))
            .Select(block => new PolicyRoute(
                Regex.Match(block, @"- receiver: (\S+)").Groups[1].Value,
                Regex.Matches(block, @"\n {10}- ([^\n]+)").Select(m => m.Groups[1].Value).ToArray(),
                Regex.IsMatch(block, @"\n {8}continue: true\b"),
                block))
            .ToList();
    }

    private static string RootReceiver() =>
        Regex.Match(Read("policies.yml"), @"\n  - orgId: 1\n    receiver: (\S+)\n").Groups[1].Value;

    /// <summary>Alertmanager routing of one label set through policies.yml (one level of child routes).</summary>
    private static string[] Route(IReadOnlyDictionary<string, string> labels)
    {
        var receivers = new List<string>();
        foreach (var route in PolicyRoutes())
        {
            if (!route.Matchers.All(m => Matches(m, labels))) continue;
            receivers.Add(route.Receiver);
            if (!route.Continue) break;
        }
        if (receivers.Count == 0) receivers.Add(RootReceiver());
        return receivers.ToArray();
    }

    private static bool Matches(string matcher, IReadOnlyDictionary<string, string> labels)
    {
        var m = Regex.Match(matcher, @"^([a-z_]+) (=~|!~|!=|=) ""?(.*?)""?$");
        Assert.True(m.Success, $"unsupported matcher {matcher}");
        var value = labels.TryGetValue(m.Groups[1].Value, out var v) ? v : "";
        var expected = m.Groups[3].Value;
        return m.Groups[2].Value switch
        {
            "=" => value == expected,
            "!=" => value != expected,
            "=~" => Regex.IsMatch(value, $"^(?:{expected})$"),
            _ => !Regex.IsMatch(value, $"^(?:{expected})$"),
        };
    }

    /// <summary>The labels a firing alert of this rule carries: alertname = title, plus the rule's labels.</summary>
    private static Dictionary<string, string> RuleLabels(string uid)
    {
        var block = RuleBlock(uid);
        var labels = new Dictionary<string, string>
        {
            ["alertname"] = Regex.Match(block, @"\n {8}title: ([^\n]+)\n").Groups[1].Value,
            ["grafana_folder"] = "Skinora Alarmları",
        };
        var section = Regex.Match(block, @"\n {8}labels:\n((?: {10}[a-z_]+: [^\n]+\n)+)").Groups[1].Value;
        foreach (Match m in Regex.Matches(section, @" {10}([a-z_]+): ([^\n]+)\n"))
        {
            labels[m.Groups[1].Value] = m.Groups[2].Value;
        }
        Assert.True(labels.ContainsKey("severity"), $"{uid} has no severity");
        return labels;
    }

    [Fact]
    public void MoneyContactPoint_HasTelegramAndEmail()
    {
        var text = Read("contactpoints.yml");
        var start = text.IndexOf("    name: money-alarm\n", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var block = text[start..];

        Assert.Contains("type: telegram", block);
        Assert.Contains("chatid: '${TELEGRAM_CHAT_ID}'", block);
        Assert.Contains("type: email", block);
        Assert.Contains("addresses: '${ALERT_EMAIL_TO}'", block);
    }

    [Fact]
    public void ContactPointTemplates_ArePlainGrafanaTemplates()
    {
        var text = Read("contactpoints.yml");

        // The T16 {{ `{{ … }}` }} escaping made Grafana print the template text.
        Assert.DoesNotContain("{{ `", text);
        Assert.Contains("{{ if .Alerts.Firing }}", text);
        // Grafana's provisioning interpolates $NAME: only the three placeholders
        // the render step substitutes may contain "$".
        var dollars = Regex.Matches(text, @"\$\{?[A-Za-z_]+\}?").Select(m => m.Value).ToHashSet();
        Assert.Equal(new HashSet<string> { "${TELEGRAM_BOT_TOKEN}", "${TELEGRAM_CHAT_ID}", "${ALERT_EMAIL_TO}" }, dollars);
    }

    [Fact]
    public void T165Group_HasNoDollarSign()
    {
        var text = Read("rules.yml");
        var start = text.IndexOf("    name: Skinora Notification And Money Alerts", StringComparison.Ordinal);
        var end = text.IndexOf("    name: Skinora Critical Alerts", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        Assert.DoesNotContain("$", text[start..end]);
    }

    [Fact]
    public void AwaitingApprovalRule_ReadsThePublishedGauge()
    {
        var observer = new PrometheusOutboundQueueObserver();
        observer.ReportAwaitingApproval(BlockchainNetwork.TRON, 3, 120);
        Assert.Equal(3, PrometheusOutboundQueueObserver.AwaitingApprovalRows.WithLabels("TRON").Value);
        Assert.Equal(120, PrometheusOutboundQueueObserver.AwaitingApprovalOldestSeconds.WithLabels("TRON").Value);

        var block = RuleBlock("outbound-awaiting-approval");
        Assert.Contains($"max by (network) ({PrometheusOutboundQueueObserver.AwaitingApprovalRows.Name}) or vector(0)", block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
    }

    /// <summary>T177 — one alert instance per held row, so the same row is never a new alarm.</summary>
    [Fact]
    public void SanctionedDestinationRule_ReadsThePublishedGauge_PerRow()
    {
        var row = new SanctionedDestinationRow(
            Guid.NewGuid(), BlockchainNetwork.ETHEREUM, BlockchainTransactionType.LATE_PAYMENT_REFUND);
        var observer = new PrometheusOutboundQueueObserver();
        var series = PrometheusOutboundQueueObserver.SanctionedDestination
            .WithLabels("ETHEREUM", "LATE_PAYMENT_REFUND", row.Id.ToString("D"));

        observer.ReportSanctionedDestinations([row]);
        Assert.Equal(1, series.Value);
        observer.ReportSanctionedDestinations([]);
        Assert.Equal(0, series.Value);

        var block = RuleBlock("outbound-destination-sanctioned");
        Assert.Contains(
            $"max by (network, type, row) ({PrometheusOutboundQueueObserver.SanctionedDestination.Name}) or vector(0)",
            block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
    }

    [Fact]
    public void HotWalletRule_ReadsThePublishedGauge()
    {
        var observer = new PrometheusHotWalletThresholdObserver();
        observer.Report(BlockchainNetwork.TRON, "USDT", HotWalletMonitorService.DirectionUpper, breached: true);
        Assert.Equal(1, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);
        observer.Report(BlockchainNetwork.TRON, "USDT", HotWalletMonitorService.DirectionUpper, breached: false);
        Assert.Equal(0, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);

        var block = RuleBlock("hot-wallet-threshold-breached");
        Assert.Contains($"max by (network, asset, direction) (last_over_time({PrometheusHotWalletThresholdObserver.Breached.Name}[10m])) or vector(0)", block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
    }

    [Fact]
    public void HotWalletGauges_ArePerNetwork_ForEthereumToo()
    {
        // T170 — EthereumHotWalletUsdtLimitUnmonitored: the same series carry
        // Ethereum's hot wallet, with the balance and the limit beside the flag.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero));
        var observer = new PrometheusHotWalletThresholdObserver(clock);
        observer.Report(BlockchainNetwork.ETHEREUM, "USDT", HotWalletMonitorService.DirectionUpper, breached: true);
        observer.ReportBalance(BlockchainNetwork.ETHEREUM, "USDT", 4500m);
        observer.ReportThreshold(BlockchainNetwork.ETHEREUM, "USDT", HotWalletMonitorService.DirectionUpper, 4000m);

        Assert.Equal(1, PrometheusHotWalletThresholdObserver.Breached.WithLabels("ETHEREUM", "USDT", "upper").Value);
        Assert.Equal(4500, PrometheusHotWalletThresholdObserver.Balance.WithLabels("ETHEREUM", "USDT").Value);
        Assert.Equal(4000, PrometheusHotWalletThresholdObserver.Threshold.WithLabels("ETHEREUM", "USDT", "upper").Value);
        Assert.Equal("skinora_backend_hot_wallet_balance", PrometheusHotWalletThresholdObserver.Balance.Name);
        Assert.Equal("skinora_backend_hot_wallet_threshold", PrometheusHotWalletThresholdObserver.Threshold.Name);

        observer.ReportThreshold(BlockchainNetwork.ETHEREUM, "USDT", HotWalletMonitorService.DirectionUpper, null);
        Assert.DoesNotContain(
            PrometheusHotWalletThresholdObserver.Threshold.GetAllLabelValues(),
            l => l.SequenceEqual(new[] { "ETHEREUM", "USDT", "upper" }));
        observer.Report(BlockchainNetwork.ETHEREUM, "USDT", HotWalletMonitorService.DirectionUpper, breached: false);
    }

    [Fact]
    public void HotWalletMonitorStaleRule_ReadsTheLastCheckTimestamp_SeededByTheFirstAttempt()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero));
        var observer = new PrometheusHotWalletThresholdObserver(clock);
        var label = BlockchainNetwork.ETHEREUM.ToString();

        // The first attempt seeds the series; a later failed attempt does not
        // move it (the age keeps growing), a completed check does.
        observer.ReportAttempt(BlockchainNetwork.ETHEREUM);
        var seeded = PrometheusHotWalletThresholdObserver.LastCheck.WithLabels(label).Value;
        Assert.True(seeded > 0);
        clock.Advance(TimeSpan.FromHours(3));
        observer.ReportAttempt(BlockchainNetwork.ETHEREUM);
        Assert.Equal(seeded, PrometheusHotWalletThresholdObserver.LastCheck.WithLabels(label).Value);
        observer.ReportChecked(BlockchainNetwork.ETHEREUM);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(), PrometheusHotWalletThresholdObserver.LastCheck.WithLabels(label).Value);

        var block = RuleBlock("hot-wallet-monitor-stale");
        Assert.Contains($"(time() - max by (network) (last_over_time({PrometheusHotWalletThresholdObserver.LastCheck.Name}[10m]))) or vector(0)", block);
        Assert.Matches(@"type: gt\s+params: \[7200\]", block);
        Assert.Contains("category: money", block);
    }

    [Fact]
    public void BlockchainServiceDegradedRule_ReadsTheProbeOutageState_PerNetwork()
    {
        // T170 — the probe's debounced outage reached only the admin panel.
        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainEthereum, healthy: false, inOutage: true);
        Assert.Equal(1, PlatformHealthMetrics.BlockchainServiceDegraded.WithLabels("ETHEREUM").Value);
        Assert.Equal(0, PlatformHealthMetrics.ComponentUp.WithLabels(PlatformComponents.BlockchainEthereum).Value);
        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainEthereum, healthy: true, inOutage: false);
        Assert.Equal(0, PlatformHealthMetrics.BlockchainServiceDegraded.WithLabels("ETHEREUM").Value);
        Assert.Equal(1, PlatformHealthMetrics.ComponentUp.WithLabels(PlatformComponents.BlockchainEthereum).Value);

        // Steam has an up series but no network outage series.
        PlatformHealthMetrics.Publish(PlatformComponents.Steam, healthy: true, inOutage: false);
        Assert.DoesNotContain(
            PlatformHealthMetrics.BlockchainServiceDegraded.GetAllLabelValues(),
            l => l.Single() == PlatformComponents.Steam);

        var block = RuleBlock("blockchain-service-degraded");
        Assert.Contains(DegradedExpression, block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Contains("severity: critical", block);
    }

    /// <summary>The network's last known state, for the networks this backend probes.</summary>
    private static readonly string DegradedExpression =
        $"expr: max by (network) (last_over_time({PlatformHealthMetrics.BlockchainServiceDegraded.Name}[1d]))"
        + $" and on (network) {PlatformHealthMetrics.BlockchainServiceProbed.Name}\n";

    /// <summary>
    /// T229 tur 2 bulgu 2 (⚠ PARA) — the failure count starts again with the backend: the 0 published
    /// until the third failure resolved the open alarm of a network that was still down.
    /// </summary>
    [Fact]
    public void BlockchainServiceDegraded_SaysNothing_UntilTheProbeKnows()
    {
        var degraded = PlatformHealthMetrics.BlockchainServiceDegraded;
        var probed = PlatformHealthMetrics.BlockchainServiceProbed;
        foreach (var gauge in new[] { degraded, probed })
        {
            foreach (var labels in gauge.GetAllLabelValues().ToList()) gauge.RemoveLabelled(labels);
        }

        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainTron, healthy: false, inOutage: false);
        Assert.Empty(degraded.GetAllLabelValues()); // one failed probe: neither healthy nor an outage
        Assert.Equal(["TRON"], Assert.Single(probed.GetAllLabelValues())); // a network that is not probed is not listed
        Assert.Equal(1, probed.WithLabels("TRON").Value);

        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainTron, healthy: false, inOutage: true);
        Assert.Equal(1, degraded.WithLabels("TRON").Value);

        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainTron, healthy: true, inOutage: false);
        Assert.Equal(0, degraded.WithLabels("TRON").Value);
        PlatformHealthMetrics.Publish(PlatformComponents.BlockchainTron, healthy: false, inOutage: false);
        Assert.Equal(0, degraded.WithLabels("TRON").Value); // one failure after a healthy probe changes nothing
    }

    [Theory]
    [InlineData("blockchain-service-degraded", "0s")]
    [InlineData("hot-wallet-monitor-stale", "0s")]
    [InlineData("hot-wallet-threshold-breached", "0s")]
    public void BackendMoneyRules_HoldTheirProductionPendingPeriod(string uid, string expected)
    {
        // T170 S4-2 — a `for:` drifting from 0s to 1h still loads and still
        // "fires", an hour late. The probe and the monitor already debounce,
        // so these rules fire at once.
        var match = Regex.Match(RuleBlock(uid), @"^ {8}for: (\S+)$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{uid} has no for:");
        Assert.Equal(expected, match.Groups[1].Value);
    }

    [Fact]
    public void NetworkAlertGroup_HasNoDollarSign()
    {
        // Grafana's provisioning interpolates $NAME — the T170 group must not
        // carry one (a PromQL regex anchor would be eaten).
        var text = Read("rules.yml");
        var start = text.IndexOf("    name: Skinora Network Alerts", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.DoesNotContain("$", text[start..]);
    }

    [Fact]
    public void ReconciliationMismatchRule_ReadsThePublishedGauge_PerNetworkAndScope()
    {
        // T165 düzeltme turu (doğrulama bulgu 1, ⚠ PARA): the mismatch reached
        // only the panel. The observer publishes the count per network and
        // scope; the rule fires above 0 (critical, money) and resolves at 0.
        var observer = new PrometheusReconciliationRunObserver(TimeProvider.System);
        observer.ReportMismatches(BlockchainNetwork.ETHEREUM, ReconciliationScope.HotWallet, 2);
        observer.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 0);
        Assert.Equal(2, PrometheusReconciliationRunObserver.Mismatches.WithLabels("ETHEREUM", "HotWallet").Value);
        Assert.Equal(0, PrometheusReconciliationRunObserver.Mismatches.WithLabels("TRON", "HotWallet").Value);
        observer.ReportMismatches(BlockchainNetwork.ETHEREUM, ReconciliationScope.HotWallet, 0);
        Assert.Equal(0, PrometheusReconciliationRunObserver.Mismatches.WithLabels("ETHEREUM", "HotWallet").Value);
        Assert.Equal("skinora_backend_reconciliation_mismatches", PrometheusReconciliationRunObserver.Mismatches.Name);

        var block = RuleBlock("reconciliation-mismatch");
        Assert.Contains($"max by (network, scope) (last_over_time({PrometheusReconciliationRunObserver.Mismatches.Name}[10m])) or vector(0)", block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Contains("for: 0s", block);
        Assert.Contains("severity: critical", block);
    }

    [Fact]
    public void MoneyEmailSubject_HasNoTrailingNewline()
    {
        // T165 düzeltme turu (doğrulama bulgu 3): a literal `|` block kept its
        // final newline — the subject arrived as "[Skinora] PARA ALARMI (1)=0A".
        var text = Read("contactpoints.yml");
        var block = text[text.IndexOf("    name: money-alarm\n", StringComparison.Ordinal)..];
        // T172j: the Turkish body (message) follows the subject; the subject is
        // still one folded line.
        Assert.Matches(@"\n          subject: >-\n            \{\{ if \.Alerts\.Firing \}\}[^\n]*\{\{ end \}\}\n          message: ", block);
    }

    [Fact]
    public void AdminMoneyAlarmRule_FiresForAnHourAfterTheLatestAlarm()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero));
        new PrometheusAdminMoneyAlarmObserver(clock).Raised("notifications.refund-blocked-admin");
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(),
            PrometheusAdminMoneyAlarmObserver.LastRaised.WithLabels("notifications.refund-blocked-admin").Value);

        var block = RuleBlock("admin-money-alarm-raised");
        Assert.Contains($"(time() - max by (kind) ({PrometheusAdminMoneyAlarmObserver.LastRaised.Name})) or vector(1e12)", block);
        Assert.Matches(@"type: lt\s+params: \[3600\]", block);
        Assert.Contains("severity: critical", block);
    }

    /// <summary>
    /// T198 — a kind raised outside the notification consumers has no admin
    /// notification: the rule's text is the only place that says what it is.
    /// </summary>
    [Fact]
    public void AdminMoneyAlarmRule_ExplainsTheWrongNetworkKind() =>
        Assert.Contains(
            Skinora.Transactions.Application.PaymentAddresses.HttpBlockchainSidecarClient.WrongNetworkAlarmKind,
            RuleBlock("admin-money-alarm-raised"));

    /// <summary>T226 — likewise, and the text names the setting to compare first.</summary>
    [Fact]
    public void AdminMoneyAlarmRule_ExplainsTheTronWalletMismatchKind()
    {
        var block = RuleBlock("admin-money-alarm-raised");
        Assert.Contains(
            Skinora.Transactions.Application.Transfers.OutgoingTransferDispatchJob.TronWalletMismatchAlarmKind, block);
        Assert.Contains("HOT_WALLET_ADDRESS", block);
    }

    [Fact]
    public void ChannelMisconfiguredRule_ReadsTheStateTheReporterPublishes()
    {
        var channels = NotificationChannelAvailability.FromConfiguration(key => key switch
        {
            "Telegram:Provider" => "telegram",
            _ => null,
        });
        NotificationChannelStatusReporter.Report(channels, isDevelopment: false, NullLogger.Instance);

        Assert.Equal(1, NotificationChannelStatusReporter.ChannelState.WithLabels("TELEGRAM", "misconfigured").Value);
        Assert.Equal(0, NotificationChannelStatusReporter.ChannelState.WithLabels("TELEGRAM", "live").Value);
        Assert.Equal(1, NotificationChannelStatusReporter.ChannelState.WithLabels("EMAIL", "stub").Value);

        var block = RuleBlock("notification-channel-misconfigured");
        Assert.Contains($"max by (channel) ({NotificationChannelStatusReporter.ChannelState.Name}{{state=\"misconfigured\"}}) or vector(0)", block);
        Assert.DoesNotContain("category: money", block);
    }

    [Fact]
    public void DeliveryExhaustedRule_ReadsThePublishedTimestamp()
    {
        var block = RuleBlock("notification-delivery-exhausted");
        Assert.Contains($"(time() - max by (channel) ({PrometheusNotificationAdminAlertSink.LastExhausted.Name})) or vector(1e12)", block);
        Assert.Matches(@"type: lt\s+params: \[3600\]", block);
    }

    /// <summary>The text of one named template, up to the next definition.</summary>
    private static string TemplateDefinition(string templates, string name)
    {
        var start = templates.IndexOf($"{{{{ define \"{name}\" -}}}}", StringComparison.Ordinal);
        Assert.True(start >= 0, $"templates.yml has no template {name}");
        var next = templates.IndexOf("{{ define \"", start + 1, StringComparison.Ordinal);
        return next < 0 ? templates[start..] : templates[start..next];
    }

    // ---- T172n — the backend's outage notice is silenced only where Grafana covers it ----

    [Fact]
    public void SilencedOutageComponents_AreExactlyTheProbedNetworks()
    {
        // A component's Telegram / e-mail copy is dropped only when the probe
        // publishes its outage state to skinora_backend_blockchain_service_degraded
        // (PlatformHealthMetrics.Publish: every component with a network). A new
        // network fails here until it is placed in the set; STEAM stays out.
        var silenced = PlatformOutageAdminNotificationConsumer.ComponentsAlertedByGrafana;
        foreach (var component in PlatformComponents.All)
        {
            Assert.Equal(PlatformComponents.TryGetNetwork(component, out _), silenced.Contains(component));
        }
        Assert.Subset(PlatformComponents.All.ToHashSet(), silenced.ToHashSet());
        Assert.DoesNotContain(PlatformComponents.Steam, silenced);
    }

    [Fact]
    public void SilencedOutageComponents_AreCoveredByTheMoneyAlarm_OnTelegramAndEmail_WithNoDelay()
    {
        // The rule fires on the very state the backend notice reported (the
        // debounced outage, set in the same probe run), at once (for: 0s), and
        // resolves when the probe sees the service healthy again — the
        // RECOVERED notice's counterpart is Grafana's "ÇÖZÜLDÜ".
        var block = RuleBlock("blockchain-service-degraded");
        Assert.Contains(DegradedExpression, block);
        Assert.Matches(@"type: gt\s+params: \[0\]", block);
        Assert.Contains("\n        for: 0s\n", block);
        Assert.Equal(new[] { "money-alarm" }, Route(RuleLabels("blockchain-service-degraded")));

        // The channels the backend drops are exactly the money alarm's (Telegram + e-mail).
        Assert.Equal(
            new HashSet<NotificationChannel> { NotificationChannel.TELEGRAM, NotificationChannel.EMAIL },
            PlatformOutageAdminNotificationConsumer.ChannelsCoveredByGrafana.ToHashSet());
        MoneyContactPoint_HasTelegramAndEmail();

        foreach (var component in PlatformOutageAdminNotificationConsumer.ComponentsAlertedByGrafana)
        {
            Assert.True(PlatformComponents.TryGetNetwork(component, out var network));
            PlatformHealthMetrics.Publish(component, healthy: false, inOutage: true);
            Assert.Equal(1, PlatformHealthMetrics.BlockchainServiceDegraded.WithLabels(network.ToString()).Value);
            PlatformHealthMetrics.Publish(component, healthy: true, inOutage: false);
            Assert.Equal(0, PlatformHealthMetrics.BlockchainServiceDegraded.WithLabels(network.ToString()).Value);
        }
    }

    [Fact]
    public void Steam_HasNoRuleOnItsProbeState_SoItsOutageNoticeKeepsEveryChannel()
    {
        // STEAM's probe DEGRADED (Steam Web API / Community unreachable, or the
        // service down) has no Grafana counterpart: steam-sidecar-down sees only
        // an unreachable service. If a rule on the probe's per-component series is
        // added, this fails and STEAM's silencing has to be decided (T172n).
        // A rule's query part: from `data:` to its `for:` (annotations, which may
        // name the series for the operator, come after).
        var queries = Regex.Matches(Read("rules.yml"), @"\n {8}data:\n(.*?)\n {8}for: ", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Equal(MoneyRules.Length + NonMoneyRules.Length, queries.Count);
        Assert.DoesNotContain(queries, q => q.Contains(PlatformHealthMetrics.ComponentUp.Name, StringComparison.Ordinal));
        Assert.DoesNotContain(PlatformComponents.Steam, PlatformOutageAdminNotificationConsumer.ComponentsAlertedByGrafana);
    }

    private static string RuleBlock(string uid)
    {
        var text = Read("rules.yml");
        var start = text.IndexOf($"- uid: {uid}\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"rules.yml has no rule {uid}");
        var next = text.IndexOf("\n      - uid: ", start + 1, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }

    private static string Read(string file) => ReadRepo("infra", "grafana", "provisioning", "alerting", file);

    private static string ReadRepo(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }
        if (dir is null) throw new InvalidOperationException("Repository root (docker-compose.yml) not found.");
        return File.ReadAllText(Path.Combine([dir.FullName, .. parts])).Replace("\r\n", "\n");
    }
}
