// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The redesigned overview and accounts pages (P2-5).</summary>
public sealed class DashboardAndAccountsTests
{
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static UiAppContext OfflineContext() =>
        TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("No transport in this test.")).Context;

    private static AcpEventPushEnvelope LiveEvent(string json) =>
        new() { Topic = AcpTopics.RequestLive, Data = JsonDocument.Parse(json).RootElement.Clone() };

    private static IReadOnlyList<NotificationMessage> Notifications(UiAppContext context) =>
        ((InlineNotificationService)context.Notifications).Active;

    [Fact]
    public void Dashboard_OverviewShowsKpisReadinessRoutingAndHealth()
    {
        var dashboard = new DashboardQueueViewModel(OfflineContext());
        var rotation = new RotationDto
        {
            PreferredAccountId = "demo-01",
            NextAccountId = "demo-01",
            Accounts =
            [
                new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com", BenefitTier = "pro" },
                new AccountDto { Id = "demo-02", Email = "two@example.com", Disabled = true },
                new AccountDto { Id = "demo-03", Expired = true },
            ],
        };
        var usage = new UsageSummaryDto
        {
            Records =
            [
                new UsageGroupDto { Account = "demo-01", Model = "gemini-3.1-flash-lite", Success = 5, Failure = 1 },
                new UsageGroupDto { Account = "demo-01", Model = "gemini-3.1-pro", Success = 3, Failure = 1 },
                new UsageGroupDto { Account = "demo-02", Model = "gemini-3.1-flash-lite", Success = 2 },
            ],
            Totals = new UsageTotalDto { Success = 10, Failure = 2 },
        };
        var catalog = new ModelCatalogDto { Models = [new ModelDto { Name = "models/a" }, new ModelDto { Name = "models/b" }] };

        dashboard.ApplyOverview(rotation, usage, new KeyListDto(), catalog);
        dashboard.ApplyStatus(new StatusDto { Running = true, Ready = false, Version = "1.2.3", UptimeSeconds = 90, Queued = 2, Connections = 5 });

        Assert.Equal("未就绪", dashboard.ServiceStateText);
        Assert.Equal("检查前提", dashboard.ServiceBadgeText);
        Assert.Equal(SemanticTone.Caution, dashboard.ServiceBadgeTone);
        Assert.True(dashboard.IsNotReady);
        Assert.StartsWith("尚未配置任何 API 密钥", dashboard.ReadinessText);
        Assert.EndsWith("。", dashboard.ReadinessText);
        Assert.Equal("2 · 5", dashboard.QueueValueText);

        Assert.Equal("1 / 3", dashboard.AccountsValueText);
        Assert.Equal("2 个不可用", dashboard.AccountsCaption);
        Assert.Equal("12", dashboard.RequestsValueText);
        Assert.Equal("成功率 83.3% · 失败 2", dashboard.RequestsCaption);
        Assert.Equal("2 个已缓存", dashboard.ModelCountCaption);
        Assert.Equal("Demo One", dashboard.PreferredAccountText);
        Assert.True(dashboard.HasPreferredAccount);
        Assert.True(dashboard.CanStartProbe);
        Assert.True(dashboard.CanStartRotate);
        Assert.Contains("ais2api 1.2.3", dashboard.FooterText);

        Assert.Equal(3, dashboard.AccountHealth.Count);
        AccountHealthItemViewModel first = dashboard.AccountHealth[0];
        Assert.True(first.IsPreferred);
        Assert.Equal((8L, 2L), (first.Success, first.Failure));
        Assert.Equal(("Pro", true), (first.TierText, first.TierKnown));
        Assert.Equal("one@example.com", first.Caption);
        Assert.Equal(("已禁用", false), (dashboard.AccountHealth[1].StateText, dashboard.AccountHealth[1].TierKnown));
        Assert.Equal("demo-03", dashboard.AccountHealth[2].Caption);

        // Quick actions wait for the running one.
        dashboard.RunningAction = "probe";
        Assert.True(dashboard.IsProbing);
        Assert.False(dashboard.CanStartProbe);
        Assert.False(dashboard.CanStartRotate);
        Assert.False(dashboard.CanStartAction);

        // A ready gateway with a key shows no readiness warning.
        dashboard.ApplyOverview(rotation, usage, new KeyListDto { Keys = [new KeyDto { Id = "k1" }] }, catalog);
        dashboard.ApplyStatus(new StatusDto { Running = true, Ready = true, Active = true });
        Assert.False(dashboard.IsNotReady);
        Assert.Equal("正在生成", dashboard.ServiceBadgeText);
    }

    [Fact]
    public void Dashboard_LiveEventsUpdateTheActiveRequestAndItsTrend()
    {
        var dashboard = new DashboardQueueViewModel(OfflineContext());
        dashboard.ApplyQueueSnapshot(new QueueSnapshotDto
        {
            Active = new QueueActiveRequestDto
            {
                RequestId = "req-1",
                Model = "models/gemini-3.1-flash-lite",
                ElapsedMs = 3000,
                FirstTokenMs = 500,
                ProducedTokens = 100,
                TokensPerSecond = 40,
            },
        });
        Assert.Equal([40.0], dashboard.TokensPerSecondSamples);
        Assert.False(dashboard.HasTokensPerSecondTrend);

        // Streaming progress: the value uses the server formula, the trend the speed since the last push.
        dashboard.HandleRequestLiveEvent(LiveEvent(
            """{"phase":"streaming","request_id":"req-1","elapsed_ms":3500,"first_token_ms":500,"produced_tokens":130}"""));
        Assert.Equal("43.3", dashboard.ActiveTpsText);
        Assert.Equal("130", dashboard.ActiveTokensText);
        Assert.Equal([40.0, 60.0], dashboard.TokensPerSecondSamples);
        Assert.True(dashboard.HasTokensPerSecondTrend);

        // Continuation pushes do not touch the live request.
        dashboard.HandleRequestLiveEvent(LiveEvent("""{"phase":"continuation","request_id":"req-1"}"""));
        Assert.Equal(2, dashboard.TokensPerSecondSamples.Count);

        // A new request restarts the trend.
        dashboard.HandleRequestLiveEvent(LiveEvent(
            """{"phase":"first_token","request_id":"req-2","elapsed_ms":800,"first_token_ms":800,"produced_tokens":1,"model":"models/gemini-3.1-pro"}"""));
        Assert.Equal("req-2", dashboard.ActiveRequestId);
        Assert.Equal("gemini-3.1-pro", dashboard.ActiveModelText);

        // Right after the first token there is no meaningful speed yet.
        Assert.Equal("—", dashboard.ActiveTpsText);
        Assert.Empty(dashboard.TokensPerSecondSamples);

        for (int i = 1; i <= DashboardQueueViewModel.SparklineCapacity + 5; i++)
        {
            dashboard.HandleRequestLiveEvent(LiveEvent(
                $$"""{"phase":"streaming","request_id":"req-2","elapsed_ms":{{800 + (i * 250)}},"first_token_ms":800,"produced_tokens":{{i * 10}}}"""));
        }

        Assert.Equal(DashboardQueueViewModel.SparklineCapacity, dashboard.TokensPerSecondSamples.Count);
        Assert.Equal(40.0, dashboard.TokensPerSecondSamples[^1]);

        // A snapshot without an active request ends it.
        dashboard.HandleRequestLiveEvent(LiveEvent("""{"active":null,"queued":[]}"""));
        Assert.False(dashboard.HasActiveRequest);
        Assert.Empty(dashboard.TokensPerSecondSamples);
        Assert.Equal("—", dashboard.ActiveTpsText);
    }

    [Fact]
    public async Task Accounts_FilterSelectAndEditTheFingerprint()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        JsonElement? fingerprintUpdate = null;
        var view = new FingerprintViewDto
        {
            Seed = 424242,
            Platform = "windows",
            Backend = "auto",
            EffectiveBackend = "camoufox",
            Identity = "firefox",
            SpidermonkeyAvailable = false,
            Timezone = string.Empty,
            Locale = string.Empty,
            EffectiveTimezone = "Asia/Shanghai",
            EffectiveLocale = "en-US",
            HostTimezone = "Asia/Shanghai",
            HostLocale = "en-US",
        };

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            AcpRpcResponseEnvelope response = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(new AccountsListResponse
                {
                    PreferredAccountId = "demo-01",
                    Accounts =
                    [
                        new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com", AuthUser = "0" },
                        new AccountDto { Id = "demo-02", Name = "Demo Two", Disabled = true },
                        new AccountDto
                        {
                            Id = "demo-03",
                            Name = "Demo Three",
                            Failures = [new CooldownDto { Model = "*", Until = Now + 600, Count = 2, Kind = "rate_limit" }],
                            DailyUsage = [new DailyUsageDto { Model = "models/gemini-3.1-pro", Requests = 50, Tokens = 10, RequestLimit = 50, Exhausted = true }],
                        },
                    ],
                }, AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(view, AcpJsonContext.Default.FingerprintViewDto),
                AcpMethods.AccountsFingerprintUpdate => UpdateFingerprint(p),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(response);
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        await accounts.RefreshAsync();

        Assert.True(accounts.HasLoaded);
        Assert.Equal(3, accounts.Accounts.Count);
        Assert.Equal(["全部 3", "可用 1", "不可用 2"], accounts.FilterOptions.Select(static option => option.Text));
        Assert.Null(accounts.SelectedAccount);
        Assert.True(accounts.IsListVisible);
        Assert.False(accounts.CanGoBack);

        AccountRowViewModel cooling = accounts.Accounts[2];
        Assert.Equal("冷却中", cooling.StateText);
        Assert.Equal("全局（所有模型）", Assert.Single(cooling.Cooldowns).ModelText);
        Assert.True(cooling.CanClearCooldowns);
        Assert.Equal(("1 个模型用完", 1.0), (cooling.QuotaText, cooling.QuotaRatio));
        Assert.Equal("D", cooling.Initial);

        accounts.SelectedFilterOption = accounts.FilterOptions[2];
        Assert.Equal("unavailable", accounts.StatusFilter);
        Assert.Equal(["demo-02", "demo-03"], accounts.Accounts.Select(static row => row.Id));
        accounts.SearchQuery = "three";
        Assert.Single(accounts.Accounts);
        accounts.SearchQuery = "nobody";
        Assert.True(accounts.ShowNoMatch);
        accounts.SearchQuery = string.Empty;
        accounts.StatusFilter = "all";

        // Opening a row drills into its details page and loads the fingerprint.
        await shell.NavigateToAsync(NavigationModule.Accounts);
        accounts.OpenDetailsCommand.Execute(accounts.Accounts[0]);
        Assert.Equal("demo-01", accounts.SelectedAccount?.Id);
        Assert.True(accounts.IsDetailsOpen);
        Assert.False(accounts.IsListVisible);
        Assert.Equal(accounts.SelectedAccount!.DisplayName, accounts.SubPageTitle);
        Assert.True(accounts.CanGoBack);
        Assert.True(shell.CanGoBack);
        await TestWait.UntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");
        Assert.Equal("424242", accounts.FingerprintSeedText);
        Assert.Equal("Firefox · Windows", accounts.FingerprintIdentityText);
        Assert.Equal("跟随本机（Asia/Shanghai）", accounts.TimezoneWatermark);
        Assert.Equal([BackendChoice.Auto, BackendChoice.Camoufox], accounts.BackendChoices);
        Assert.False(accounts.CanSaveFingerprint);

        accounts.FingerprintTimezone = "Not a zone";
        Assert.True(accounts.HasFingerprintValidationError);
        Assert.False(accounts.CanSaveFingerprint);
        accounts.FingerprintTimezone = "Europe/Berlin";
        Assert.True(accounts.CanSaveFingerprint);
        await accounts.SaveFingerprintAsync();

        Assert.NotNull(fingerprintUpdate);
        JsonElement sent = fingerprintUpdate.Value;
        Assert.Equal("demo-01", sent.GetProperty("id").GetString());
        Assert.Equal("Europe/Berlin", sent.GetProperty("timezone").GetString());
        Assert.Equal(string.Empty, sent.GetProperty("locale").GetString());
        Assert.False(sent.TryGetProperty("backend", out _));
        Assert.Equal("Europe/Berlin · en-US", accounts.FingerprintEffectiveText);
        Assert.False(accounts.IsFingerprintDirty);
        Assert.Contains(Notifications(ctx), static n => n.Title == "浏览器时区与语言已保存");

        // A refresh keeps the details page, even when a filter hides the account in the list.
        accounts.SearchQuery = "nobody";
        await accounts.RefreshAsync();
        Assert.Equal("demo-01", accounts.SelectedAccount?.Id);
        Assert.True(accounts.IsDetailsOpen);
        accounts.SearchQuery = string.Empty;

        // Back returns to the list and clears the selection.
        Assert.True(shell.TryGoBack());
        Assert.True(accounts.IsListVisible);
        Assert.Null(accounts.SelectedAccount);
        Assert.False(shell.CanGoBack);

        // The backup and sync page lists every account, whatever the filter.
        accounts.SelectedFilterOption = accounts.FilterOptions[1];
        accounts.OpenTransferCommand.Execute(null);
        Assert.True(accounts.IsTransferOpen);
        Assert.Equal("加密备份与同步", accounts.SubPageTitle);
        Assert.Equal(3, accounts.AllAccounts.Count);
        Assert.Contains("全部 3 个账号", accounts.SyncSelectionText);
        accounts.AllAccounts[1].IsSelectedForSync = true;
        Assert.Equal("已选择 1 个账号。", accounts.SyncSelectionText);

        // Choosing the current page again in the navigation returns to its top level.
        await shell.NavigateToAsync(NavigationModule.Accounts);
        await TestWait.UntilAsync(() => accounts.IsListVisible, "the accounts list shows again");
        Assert.False(shell.CanGoBack);

        AcpRpcResponseEnvelope UpdateFingerprint(JsonElement? p)
        {
            fingerprintUpdate = p!.Value.Clone();
            return MockAcpServer.Ok(
                view with { Timezone = "Europe/Berlin", EffectiveTimezone = "Europe/Berlin" },
                AcpJsonContext.Default.FingerprintViewDto);
        }
    }

    [Fact]
    public async Task Accounts_ImportDirectlyOrVerified_SendsTheServerShapes()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        var imports = new List<JsonElement>();
        var probeImports = new List<JsonElement>();
        bool failNextImport = false;

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            AcpRpcResponseEnvelope response;
            if (method == AcpMethods.AccountsImport && failNextImport)
            {
                response = new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload { Status = 400, Code = "invalid_cookies", Message = "No usable cookies" },
                };
            }
            else if (method == AcpMethods.AccountsImport)
            {
                imports.Add(p!.Value.Clone());
                response = MockAcpServer.Ok(new AccountImportResponse { Imported = 1 }, AcpJsonContext.Default.AccountImportResponse);
            }
            else if (method == AcpMethods.AccountsProbeImport)
            {
                probeImports.Add(p!.Value.Clone());
                response = MockAcpServer.Ok(
                    new AccountProbeImportResponse { ImportedCount = 2, Details = new AccountProbeImportDetailsDto { DiscardedOrigins = 3 } },
                    AcpJsonContext.Default.AccountProbeImportResponse);
            }
            else
            {
                response = MockAcpServer.OkJson("{}");
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(response);
        });
        await server.StartAsync();

        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        AccountImportViewModel import = accounts.Import;

        // Direct import: the dialog opens with a cleared form; Cookie text travels as a JSON string with the optional name.
        import.CookieText = "stale text from an earlier dialog";
        accounts.OpenImportCommand.Execute(null);
        DialogRequest asked = Assert.Single(dialogs.Requests);
        Assert.Equal("导入账号", asked.Title);
        Assert.Same(import, asked.Content);
        Assert.True(asked.IsWide);
        Assert.Equal(string.Empty, import.CookieText);
        Assert.False(import.CanSubmit);
        Assert.Equal("导入", import.SubmitText);
        import.CookieText = "SID=abc; HSID=def";
        import.AccountName = "Demo";
        Assert.True(import.CanSubmit);
        Assert.True(await import.SubmitAsync());

        JsonElement direct = Assert.Single(imports);
        Assert.Equal(JsonValueKind.String, direct.GetProperty("input").ValueKind);
        Assert.Equal("SID=abc; HSID=def", direct.GetProperty("input").GetString());
        Assert.Equal("Demo", direct.GetProperty("name").GetString());
        Assert.Contains(Notifications(ctx), static n => n.Title == "已导入 1 个账号");

        // Verified import of a storage state: only the fields the server accepts.
        accounts.OpenImportCommand.Execute(null);
        import.ModeIndex = 1;
        Assert.True(import.IsVerify);
        Assert.Equal("名称前缀（可选）", import.NameLabel);
        Assert.Equal("验证并导入", import.SubmitText);
        import.CookieText = """{"cookies":[],"origins":[]}""";
        import.AccountName = "Team";
        import.AuthUser = "abc";
        Assert.True(import.IsAuthUserInvalid);
        Assert.False(import.CanSubmit);
        import.AuthUser = "1";
        import.Email = "demo@example.com";
        Assert.True(await import.SubmitAsync());

        JsonElement verified = Assert.Single(probeImports);
        Assert.Equal(JsonValueKind.Object, verified.GetProperty("storage_state").ValueKind);
        Assert.False(verified.TryGetProperty("cookies", out _));
        Assert.Equal("1", verified.GetProperty("auth_user").GetString());
        Assert.Equal("demo@example.com", verified.GetProperty("email").GetString());
        Assert.Equal("Team", verified.GetProperty("name_prefix").GetString());
        Assert.False(verified.TryGetProperty("input", out _));
        Assert.False(verified.TryGetProperty("name", out _));
        NotificationMessage done = Assert.Single(Notifications(ctx), static n => n.Title == "已验证并导入 2 个账号");
        Assert.Contains("已丢弃 3 个来源的 localStorage", done.Detail);

        // Cookie text for a verified import goes in cookies; submitting through the dialog closes it.
        bool? submitted = null;
        dialogs.ShowHandler = request =>
        {
            import.IsVerify = true;
            import.CookieText = "SID=abc";
            submitted = import.SubmitAsync().GetAwaiter().GetResult();
            return submitted == true ? new DialogResult(DialogButton.Primary) : DialogResult.None;
        };
        accounts.OpenImportCommand.Execute(null);
        Assert.True(submitted);
        Assert.Equal("SID=abc", probeImports[1].GetProperty("cookies").GetString());
        Assert.False(probeImports[1].TryGetProperty("storage_state", out _));
        Assert.False(probeImports[1].TryGetProperty("auth_user", out _));

        // Re-importing an account verifies it against its index and email.
        var row = new AccountRowViewModel(
            accounts,
            new AccountDto { Id = "demo-07", Email = "seven@example.com", AuthUser = "2" },
            isPreferred: false,
            isActiveGeneration: false,
            Now);
        dialogs.ShowHandler = static _ => DialogResult.None;
        accounts.OpenReimportCommand.Execute(row);
        Assert.Equal("重新导入 Cookie", dialogs.Requests[^1].Title);
        Assert.True(import.IsVerify);
        Assert.Equal("2", import.AuthUser);
        Assert.Equal("seven@example.com", import.Email);

        // A rejected import keeps the dialog open with the error.
        accounts.OpenImportCommand.Execute(null);
        import.CookieText = "SID=bad";
        failNextImport = true;
        Assert.False(await import.SubmitAsync());
        Assert.True(import.HasError);
        Assert.False(import.IsImporting);
        Assert.True(import.CanClose);
    }

    [Fact]
    public async Task Accounts_ProbeAndDeleteReportTheOutcome()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        var deleted = new List<string>();

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            AcpRpcResponseEnvelope response;
            if (method == AcpMethods.AccountsList)
            {
                response = MockAcpServer.Ok(new AccountsListResponse
                {
                    Accounts = [new AccountDto { Id = "demo-01", Name = "Demo One" }, new AccountDto { Id = "demo-02", Name = "Demo Two" }],
                }, AcpJsonContext.Default.AccountsListResponse);
            }
            else if (method == AcpMethods.AccountsProbe)
            {
                bool single = p is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("id", out _);
                response = MockAcpServer.OkJson(single
                    ? """{"operation_id":"op-1","status":"done","result":{"accounts":[{"account_id":"demo-01","status":"ready","email":"one@example.com"}]}}"""
                    : """{"operation_id":"op-2","status":"done","result":{"accounts":[{"account_id":"demo-01","status":"ready","email":"one@example.com"},{"account_id":"demo-02","status":"unknown","login":true}]}}""");
            }
            else if (method == AcpMethods.AccountsDelete)
            {
                deleted.Add(p!.Value.GetProperty("id").GetString()!);
                response = MockAcpServer.OkJson("{}");
            }
            else
            {
                response = MockAcpServer.OkJson("{}");
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(response);
        });
        await server.StartAsync();

        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        await accounts.RefreshAsync();

        await accounts.ProbeAccountAsync(accounts.Accounts[0]);
        NotificationMessage confirmed = Assert.Single(Notifications(ctx), static n => n.Title == "身份已确认");
        Assert.Equal("one@example.com", confirmed.Detail);

        await accounts.ProbeAllAsync();
        NotificationMessage summary = Assert.Single(Notifications(ctx), static n => n.Title == "探测完成，1 个账号未通过");
        Assert.Equal(NotificationSeverity.Warning, summary.Severity);
        Assert.Equal("Demo Two：需要重新登录（Cookie 已失效）", summary.Detail);
        Assert.False(accounts.IsProbingAll);

        dialogs.ConfirmResult = false;
        await accounts.DeleteAccountAsync(accounts.Accounts[1]);
        Assert.Empty(deleted);
        DialogRequest question = dialogs.Requests[^1];
        Assert.True(question.IsDanger);
        Assert.Contains("Demo Two", question.Message);

        dialogs.ConfirmResult = true;
        await accounts.DeleteAccountAsync(accounts.Accounts[1]);
        Assert.Equal(["demo-02"], deleted);
    }
}
