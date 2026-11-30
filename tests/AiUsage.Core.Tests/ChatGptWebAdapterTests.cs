using AiUsage.Core.Adapters.ChatGptWeb;
using AiUsage.Core.Models;

namespace AiUsage.Core.Tests;

/// <summary>
/// The fixtures are the contract the adapter is written against. FreeUsage (July 2026) and
/// BusinessUsage (November 2026) are bodies captured from live accounts; PlusUsage is the
/// two-window form the open-source Codex CLI reads from the same endpoint. When a payload
/// changes, capture the new body here first, then adjust the parser.
/// </summary>
public class ChatGptWebAdapterTests
{
    // GET /backend-api/wham/usage — live free account: one ~30d window, no secondary.
    private const string FreeUsage = """
        {
          "plan_type": "free",
          "rate_limit": {
            "allowed": true,
            "primary_window": {
              "used_percent": 5,
              "limit_window_seconds": 2592000,
              "reset_after_seconds": 2592000,
              "reset_at": 1786730882
            },
            "secondary_window": null
          }
        }
        """;

    // GET /backend-api/wham/usage — Plus/Pro: a ~5h primary and a ~7d secondary.
    private const string PlusUsage = """
        {
          "plan_type": "pro",
          "rate_limit": {
            "primary_window":   { "used_percent": 15, "reset_at": 1893456000, "limit_window_seconds": 18000 },
            "secondary_window": { "used_percent": 5,  "reset_at": 1893974400, "limit_window_seconds": 604800 }
          }
        }
        """;

    // GET /backend-api/wham/usage — live Business seat (2026-11-28, ids replaced): no
    // rate-limit window, a monthly credit cap under spend_control. spend-controls/
    // current-user/monthly-usage reported the same 2504.22 of 3500 credits at the time.
    private const string BusinessUsage =
        """{"user_id":"user-1","account_id":"acc-1","email":"someone@example.com","plan_type":"business","rate_limit":null,"code_review_rate_limit":null,"additional_rate_limits":null,"model_usage":{"gpt-6-astra":{"available":true,"available_at":null,"credits_would_enable":false}},"credits":{"has_credits":true,"unlimited":false,"overage_limit_reached":false,"balance":null,"approx_local_messages":null,"approx_cloud_messages":null},"spend_control":{"reached":false,"individual_limit":{"source":"workspace_spend_controls","unit":"credit","limit":"3500","used":"2504.219931960106","remaining":"995.7800680398941","used_percent":72,"remaining_percent":28,"reset_after_seconds":197085,"reset_at":1796083200}},"rate_limit_reached_type":null,"promo":null,"rate_limit_reset_credits":{"available_count":0,"applicable_available_count":0}}""";

    // GET /backend-api/wham/usage — a seat with neither a window nor a credit cap.
    private const string NoUsageData = """{"plan_type":"business","rate_limit":null,"spend_control":null}""";

    // ── ParseAccessToken (/api/auth/session) ──────────────────────────────────

    [Fact]
    public void ParseAccessToken_ExtractsToken()
    {
        var json = """{"accessToken":"eyJhbGci.eyJzdWIi.sig","user":{"id":"user-123"}}""";
        Assert.Equal("eyJhbGci.eyJzdWIi.sig", ChatGptWebAdapter.ParseAccessToken(json));
    }

    [Theory]
    [InlineData("{}")]                              // signed out
    [InlineData("""{"user":{"id":"user-123"}}""")]
    [InlineData("""{"accessToken":null}""")]
    [InlineData("""{"accessToken":""}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void ParseAccessToken_NoToken_ReturnsNull(string json)
        => Assert.Null(ChatGptWebAdapter.ParseAccessToken(json));

    // ── ParseAuthClaims (access-token JWT) ────────────────────────────────────

    [Fact]
    public void ParseAuthClaims_ExtractsAccountIdAndPlan_FromOpenAiAuthClaim()
    {
        var (accountId, plan) = ChatGptWebAdapter.ParseAuthClaims(Jwt("acc-xyz", "enterprise"));
        Assert.Equal("acc-xyz", accountId);
        Assert.Equal("enterprise", plan);
    }

    [Theory]
    [InlineData("""{"sub":"u1"}""")]
    // Only the namespaced claim is a known location for these.
    [InlineData("""{"chatgpt_account_id":"acc-root","chatgpt_plan_type":"plus"}""")]
    [InlineData("""{"https://api.openai.com/auth":"nope"}""")]
    public void ParseAuthClaims_NoAuthClaim_ReturnsNulls(string payload)
    {
        var jwt = $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(payload)}.sig";
        Assert.Equal((null, null), ChatGptWebAdapter.ParseAuthClaims(jwt));
    }

    [Theory]
    [InlineData("not-a-jwt")]
    [InlineData("a.!!!not-base64!!!.c")]
    [InlineData("a.bm90IGpzb24.c")] // base64 of "not json"
    public void ParseAuthClaims_Malformed_ReturnsNulls(string token)
        => Assert.Equal((null, null), ChatGptWebAdapter.ParseAuthClaims(token));

    // ── ParseSnapshots (/wham/usage) ──────────────────────────────────────────

    [Fact]
    public void ParseSnapshots_FreeAccount_ThirtyDayWindow_IsMonthly()
    {
        // It must map to Monthly: classifying it as Weekly7d once made the tile drop it
        // (its sink did not accept that window) and hang on "Loading…" forever.
        var snap = Assert.Single(ChatGptWebAdapter.ParseSnapshots(FreeUsage));

        Assert.Equal(Source.ChatGptWeb, snap.Source);
        Assert.Equal(LimitWindow.Monthly, snap.Window);
        Assert.Equal(0.05, snap.Utilization, precision: 5);
        // reset_at, not now + reset_after_seconds: the latter mirrors the window length.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1786730882), snap.ResetsAt);
    }

    [Fact]
    public void ParseSnapshots_PlusAccount_SessionAndWeeklyWindows()
    {
        var snaps = ChatGptWebAdapter.ParseSnapshots(PlusUsage);

        Assert.Equal(2, snaps.Count);
        Assert.Equal(LimitWindow.Session5h, snaps[0].Window);
        Assert.Equal(0.15, snaps[0].Utilization, precision: 5);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), snaps[0].ResetsAt);
        Assert.Equal(LimitWindow.Weekly7d, snaps[1].Window);
        Assert.Equal(0.05, snaps[1].Utilization, precision: 5);
    }

    [Fact]
    public void ParseSnapshots_BusinessSeat_MonthlyCreditCap()
    {
        var snap = Assert.Single(ChatGptWebAdapter.ParseSnapshots(BusinessUsage));

        Assert.Equal(Source.ChatGptWeb, snap.Source);
        Assert.Equal(LimitWindow.Monthly, snap.Window);
        // used / limit (2504.22 / 3500), not the rounded used_percent (72).
        Assert.Equal(0.7155, snap.Utilization, precision: 4);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), snap.ResetsAt);
    }

    [Theory]
    [InlineData("\"4000\"", 1.0)]
    [InlineData("\"-5\"",   0.0)]
    public void ParseSnapshots_CreditCap_UtilizationIsClamped(string used, double expected)
    {
        var json = CreditCap($"\"limit\":\"3500\",\"used\":{used},\"reset_at\":1796083200");
        Assert.Equal(expected, Assert.Single(ChatGptWebAdapter.ParseSnapshots(json)).Utilization);
    }

    [Theory]
    // Uncapped seats.
    [InlineData("""{"plan_type":"business","rate_limit":null,"spend_control":null}""")]
    [InlineData("""{"plan_type":"business","rate_limit":null,"spend_control":{"reached":false,"individual_limit":null}}""")]
    [InlineData("""{"plan_type":"business","rate_limit":null}""")]
    public void ParseSnapshots_NoCreditCap_ReturnsEmpty(string json)
        => Assert.Empty(ChatGptWebAdapter.ParseSnapshots(json));

    [Theory]
    [InlineData("\"limit\":\"0\",\"used\":\"0\",\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"-1\",\"used\":\"0\",\"reset_at\":1796083200")]
    // Missing fields.
    [InlineData("\"used\":\"2504.2\",\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"3500\",\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"3500\",\"used\":\"2504.2\",\"reset_after_seconds\":197085")]
    // Wrong types: limit and used are numeric strings, reset_at a number. No other form is read.
    [InlineData("\"limit\":3500,\"used\":\"2504.2\",\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"3500\",\"used\":2504.2,\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"3500\",\"used\":\"2504.2\",\"reset_at\":\"1796083200\"")]
    [InlineData("\"limit\":\"lots\",\"used\":\"2504.2\",\"reset_at\":1796083200")]
    [InlineData("\"limit\":\"\",\"used\":\"2504.2\",\"reset_at\":1796083200")]
    public void ParseSnapshots_InvalidCreditCap_ReturnsEmpty(string fields)
        => Assert.Empty(ChatGptWebAdapter.ParseSnapshots(CreditCap(fields)));

    [Theory]
    [InlineData(18000,   LimitWindow.Session5h)]  // 5h
    [InlineData(36000,   LimitWindow.Session5h)]  // 10h: still a session window
    [InlineData(36001,   LimitWindow.Weekly7d)]
    [InlineData(604800,  LimitWindow.Weekly7d)]   // 7d
    [InlineData(1209600, LimitWindow.Weekly7d)]   // 14d: still weekly
    [InlineData(1209601, LimitWindow.Monthly)]
    [InlineData(2592000, LimitWindow.Monthly)]    // 30d
    public void ParseSnapshots_WindowLength_DecidesTheLane(long seconds, LimitWindow expected)
    {
        var json = PrimaryWindow($"\"used_percent\":1,\"limit_window_seconds\":{seconds},\"reset_at\":1893456000");
        Assert.Equal(expected, Assert.Single(ChatGptWebAdapter.ParseSnapshots(json)).Window);
    }

    [Theory]
    [InlineData(130, 1.0)]
    [InlineData(-5,  0.0)]
    public void ParseSnapshots_Utilization_IsClamped(double usedPercent, double expected)
    {
        var json = PrimaryWindow($"\"used_percent\":{usedPercent},\"limit_window_seconds\":18000,\"reset_at\":1893456000");
        Assert.Equal(expected, Assert.Single(ChatGptWebAdapter.ParseSnapshots(json)).Utilization);
    }

    [Theory]
    // A window missing any of its three fields is not a window.
    [InlineData("""{"rate_limit":{"primary_window":{"limit_window_seconds":18000,"reset_at":1893456000}}}""")]
    [InlineData("""{"rate_limit":{"primary_window":{"used_percent":10,"reset_at":1893456000}}}""")]
    [InlineData("""{"rate_limit":{"primary_window":{"used_percent":10,"limit_window_seconds":18000,"reset_after_seconds":3600}}}""")]
    // Shapes the adapter used to accept on spec. None was ever observed; none is read.
    [InlineData("""{"rate_limits":{"primary":{"used_percent":12.5,"window_minutes":299,"resets_in_seconds":3600}}}""")]
    [InlineData("""{"primary":{"used_percent":80,"window_minutes":300}}""")]
    [InlineData("""{"models":{"gpt-4o":{"limit":80,"remaining":32,"reset_at":"2030-01-01T12:00:00Z"}}}""")]
    [InlineData("""[{"limit":40,"remaining":10,"reset_at":"2030-01-01T12:00:00Z"}]""")]
    [InlineData("""{"rate_limits":[{"limit":40,"remaining":10}]}""")]
    [InlineData("""{"something":"else"}""")]
    [InlineData("not json")]
    public void ParseSnapshots_NoKnownWindow_ReturnsEmpty(string json)
        => Assert.Empty(ChatGptWebAdapter.ParseSnapshots(json));

    // ── PollOnceAsync ─────────────────────────────────────────────────────────

    private const string SessionUrl = "https://chatgpt.com/api/auth/session";
    private const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";

    private static string Session(string? account, string? plan) => $$"""{"accessToken":"{{Jwt(account, plan)}}"}""";

    [Fact]
    public async Task PollOnceAsync_FreeAccount_EmitsItsWindow_ScopedToTheAccount()
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session("acc", "free"), [UsageUrl] = FreeUsage };
        var sink = new RecordingSink();

        await new ChatGptWebAdapter(fetcher).PollOnceAsync(sink, CancellationToken.None);

        Assert.Equal(LimitWindow.Monthly, Assert.Single(sink.Limits).Window);
        Assert.Equal(new[] { SessionUrl, UsageUrl }, fetcher.Requested);
        var headers = fetcher.Headers[UsageUrl]!;
        Assert.Equal($"Bearer {Jwt("acc", "free")}", headers["Authorization"]);
        Assert.Equal("acc", headers["ChatGPT-Account-Id"]);
    }

    [Fact]
    public async Task PollOnceAsync_BusinessSeat_EmitsMonthlyCreditCap_FromTheUsageBodyAlone()
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session("acc", "business"), [UsageUrl] = BusinessUsage };
        var sink = new RecordingSink();

        await new ChatGptWebAdapter(fetcher).PollOnceAsync(sink, CancellationToken.None);

        var snap = Assert.Single(sink.Limits);
        Assert.Equal(LimitWindow.Monthly, snap.Window);
        Assert.Equal(0.7155, snap.Utilization, precision: 4);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796083200), snap.ResetsAt);
        // No spend-controls request: wham/usage already carries the cap.
        Assert.Equal(new[] { SessionUrl, UsageUrl }, fetcher.Requested);
        Assert.Equal("acc", fetcher.Headers[UsageUrl]!["ChatGPT-Account-Id"]);
    }

    [Theory]
    [InlineData("business", "Business account: no usage data")]
    // Only the exact "free" plan is the free plan; a name that merely contains it is not.
    [InlineData("free_workspace", "Free_workspace account: no usage data")]
    public async Task PollOnceAsync_NonFreePlanWithNoWindowAndNoCap_IsUnavailableNotAnError(string plan, string expected)
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session("acc", plan), [UsageUrl] = NoUsageData };

        var ex = await Assert.ThrowsAsync<UsageUnavailableException>(
            () => new ChatGptWebAdapter(fetcher).PollOnceAsync(new RecordingSink(), CancellationToken.None));

        Assert.Equal(expected, ex.Message);
        Assert.Equal(new[] { SessionUrl, UsageUrl }, fetcher.Requested);
    }

    [Theory]
    [InlineData("free", "ChatGPT returned no usage data for this account. (plan: free)")]
    [InlineData("FREE", "ChatGPT returned no usage data for this account. (plan: FREE)")]
    [InlineData(null, "ChatGPT returned no usage data for this account.")]
    public async Task PollOnceAsync_NoDataOnAFreeOrUnknownPlan_IsAnError(string? plan, string expected)
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session("acc", plan), [UsageUrl] = NoUsageData };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatGptWebAdapter(fetcher).PollOnceAsync(new RecordingSink(), CancellationToken.None));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public async Task PollOnceAsync_NoAccountClaim_SendsNoAccountHeader()
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session(null, "plus"), [UsageUrl] = NoUsageData };

        await Assert.ThrowsAsync<UsageUnavailableException>(
            () => new ChatGptWebAdapter(fetcher).PollOnceAsync(new RecordingSink(), CancellationToken.None));

        Assert.Equal(new[] { SessionUrl, UsageUrl }, fetcher.Requested);
        Assert.False(fetcher.Headers[UsageUrl]!.ContainsKey("ChatGPT-Account-Id"));
    }

    [Fact]
    public async Task PollOnceAsync_UsageRequestFails_SurfacesTheErrorWithoutTryingOtherEndpoints()
    {
        var fetcher = new FakeFetcher { [SessionUrl] = Session("acc", "plus") }; // usage → HTTP 404

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => new ChatGptWebAdapter(fetcher).PollOnceAsync(new RecordingSink(), CancellationToken.None));

        Assert.Equal("ChatGPT usage request failed: HTTP 404", ex.Message);
        Assert.Equal(new[] { SessionUrl, UsageUrl }, fetcher.Requested);
    }

    [Fact]
    public async Task PollOnceAsync_SignedOutSession_AsksToReconnect()
    {
        var fetcher = new FakeFetcher { [SessionUrl] = "{}" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatGptWebAdapter(fetcher).PollOnceAsync(new RecordingSink(), CancellationToken.None));

        Assert.Contains("Reconnect ChatGPT", ex.Message);
        Assert.Equal(new[] { SessionUrl }, fetcher.Requested);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string PrimaryWindow(string fields)
        => "{\"rate_limit\":{\"primary_window\":{" + fields + "}}}";

    private static string CreditCap(string fields)
        => "{\"rate_limit\":null,\"spend_control\":{\"individual_limit\":{" + fields + "}}}";

    // An unsigned access token carrying the OpenAI auth claim; null fields are omitted.
    private static string Jwt(string? account, string? plan)
    {
        var fields = new List<string>();
        if (account is not null) fields.Add($"\"chatgpt_account_id\":\"{account}\"");
        if (plan is not null) fields.Add($"\"chatgpt_plan_type\":\"{plan}\"");
        var payload = "{\"https://api.openai.com/auth\":{" + string.Join(",", fields) + "}}";
        return $"{B64Url("{\"alg\":\"none\"}")}.{B64Url(payload)}.sig";
    }

    // Base64url-encodes a UTF-8 string the way JWT segments are encoded.
    private static string B64Url(string s)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(s);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed class FakeFetcher : Dictionary<string, string>, IBrowserFetcher
    {
        public List<string> Requested { get; } = [];
        public Dictionary<string, IReadOnlyDictionary<string, string>?> Headers { get; } = [];

        public Task<string> FetchJsonAsync(
            string url, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null)
        {
            Requested.Add(url);
            Headers[url] = headers;
            return TryGetValue(url, out var body)
                ? Task.FromResult(body)
                : Task.FromException<string>(new HttpRequestException("HTTP 404"));
        }
    }

    private sealed class RecordingSink : IUsageSink
    {
        public List<LimitSnapshot> Limits { get; } = [];
        public Task EmitLimitsAsync(IReadOnlyList<LimitSnapshot> limits) { Limits.AddRange(limits); return Task.CompletedTask; }
    }
}
