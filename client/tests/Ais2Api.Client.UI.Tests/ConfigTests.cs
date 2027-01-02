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
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Validation;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The configuration page and the admin password page it opens.</summary>
public sealed class ConfigTests
{
    [Fact]
    public void Defaults_MatchTheGateway()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var config = new ConfigViewModel(ctx);

        // include/ais2api/config.hpp
        Assert.Equal(180, config.CookieImportTimeoutSeconds);
        Assert.Equal(0, config.BrowserIdleSeconds);
        Assert.False(config.IgnoreUnsupportedParameters);
        Assert.True(config.SearchModelDropFunctions);
        Assert.Equal(90, config.RequestRetentionDays);
        Assert.Equal(32UL * 1024 * 1024, config.RequestBytes);
        Assert.Equal(64UL * 1024 * 1024, config.ObjectBytes);
        Assert.Equal(1024UL * 1024, config.RelayBytes);
        Assert.Equal(8, config.QueueSize);
        Assert.Equal(30, config.QueueSeconds);
        Assert.Equal(120, config.ResponseHeaderSeconds);
        Assert.Equal(240, config.GenerationSeconds);
        Assert.Equal(240, config.StreamIdleSeconds);
        Assert.Equal(3, config.MaxAttempts);
        Assert.Equal(1, config.MaxContinuationRetries);
        Assert.True(config.CooldownEnabled);
        Assert.Equal(60, config.CooldownRateLimitMinuteSeconds);
        Assert.Equal(20, config.CooldownRateLimitModelSeconds);
        Assert.Equal(60, config.CooldownRateLimitDaySeconds);
        Assert.True(config.CooldownDailyResetEnabled);
        Assert.Equal(300, config.CooldownPermissionSeconds);
        Assert.Equal(300, config.CooldownAuthSeconds);
        Assert.True(config.CooldownRespectRetryAfter);
        Assert.Equal(20, config.CooldownProbeIntervalSeconds);
        Assert.Equal(30, config.CooldownCongestionWindowSeconds);
        Assert.Equal(3600, config.CooldownTermsSeconds);
        Assert.Equal("auto", config.DefaultAccountBackend);
        Assert.Equal(21600, config.BackendFailoverSeconds);
        Assert.True(config.ExposeSearchVariants);
        Assert.Equal("OFF", config.DefaultSafetyThreshold);
        Assert.Equal(32, config.MaxConnections);
        Assert.Equal(30, config.HttpReadSeconds);
        Assert.Equal(256UL * 1024 * 1024, config.AdmissionMemoryBytes);
        Assert.Equal(4096, config.ToolRegistrySize);
        Assert.Equal(string.Empty, config.GithubMirror);
        Assert.Equal(GatewayConfigDefaults.PricingUrl, config.PricingUrl);
        Assert.Equal(GatewayConfigDefaults.QuotaUrl, config.QuotaUrl);
        Assert.Equal("= 256.0 MiB", config.AdmissionMemoryBytesText);

        // A gateway leaving the fields out falls back to the same values.
        config.ApplyConfigView(new ConfigViewDto { Config = new GatewayConfigDto { DataDir = "/srv/demo" } });
        Assert.Equal(GatewayConfigDefaults.QueueSize, config.QueueSize);
        Assert.Equal(GatewayConfigDefaults.RelayBytes, config.RelayBytes);
        Assert.Equal(GatewayConfigDefaults.CookieImportTimeoutSeconds, config.CookieImportTimeoutSeconds);
        Assert.Equal(GatewayConfigDefaults.CooldownEnabled, config.CooldownEnabled);
        Assert.Equal(GatewayConfigDefaults.CooldownRateLimitModelSeconds, config.CooldownRateLimitModelSeconds);
        Assert.Equal(GatewayConfigDefaults.CooldownCongestionWindowSeconds, config.CooldownCongestionWindowSeconds);
        Assert.False(config.HasValidationIssues);
        Assert.Equal("= 1.00 MiB", config.RelayBytesText);
    }

    [Fact]
    public async Task Saving_SendsTheNewlyShownLimits()
    {
        await using Harness h = await Harness.StartAsync();
        ConfigViewModel config = h.Shell.Config;
        await config.RefreshAsync();
        Assert.Equal(64UL * 1024 * 1024, config.ObjectBytes);

        config.ObjectBytes = 16UL * 1024 * 1024;
        config.RelayBytes = 2UL * 1024 * 1024;
        config.QueueSeconds = 45;
        config.StreamIdleSeconds = 300;
        config.CooldownEnabled = false;
        config.CooldownRateLimitModelSeconds = 15;
        config.CooldownProbeIntervalSeconds = 10;
        config.CooldownCongestionWindowSeconds = 45;
        await config.SaveAsync();

        Assert.False(config.HasError, config.ErrorMessage);
        GatewayConfigDto saved = Assert.Single(h.Patches);
        Assert.Equal(16UL * 1024 * 1024, saved.Limits!.ObjectBytes);
        Assert.Equal(2UL * 1024 * 1024, saved.Limits.RelayBytes);
        Assert.Equal(45, saved.Limits.QueueSeconds);
        Assert.Equal(300, saved.Limits.StreamIdleSeconds);
        Assert.NotNull(saved.Cooldown);
        Assert.False(saved.Cooldown!.Enabled);
        Assert.Equal(15, saved.Cooldown.RateLimitModelSeconds);
        Assert.Equal(10, saved.Cooldown.ProbeIntervalSeconds);
        Assert.Equal(45, saved.Cooldown.CongestionWindowSeconds);
    }

    [Fact]
    public async Task Problems_ShowUnderTheirSettings_AndBlockSaving()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var config = new ConfigViewModel(ctx);

        // Nothing is checked before a configuration is loaded (the data folder is still empty).
        config.Port = 0;
        Assert.Equal(0, config.FieldErrors.Count);

        config.ApplyConfigView(new ConfigViewDto { Config = new GatewayConfigDto { DataDir = "/srv/demo" } });
        Assert.Null(config.FieldErrors["port"]);

        config.RelayBytes = config.ObjectBytes + 1;
        Assert.Equal("不能大于单个对象上限（limits.object_bytes）。", config.FieldErrors["limits_relay_bytes"]);
        Assert.True(config.HasValidationIssues);
        Assert.Equal(Tr.ConfigIssueCount(1), config.ValidationSummary);

        config.Port = 0;
        config.ModelDefaultsJson = "{";
        Assert.StartsWith("JSON", config.FieldErrors["model_defaults"]);
        Assert.Null(config.FieldErrors["port"]); // The rest waits until every JSON setting parses.

        config.ModelDefaultsJson = "{}";
        Assert.Equal("必须在 1–65535 之间。", config.FieldErrors["port"]);
        Assert.NotNull(config.FieldErrors["limits_relay_bytes"]);

        // Saving with problems sends nothing and says why.
        await config.SaveAsync();
        Assert.False(config.HasError);
        Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Error);

        config.Port = 18451;
        config.RelayBytes = GatewayConfigDefaults.RelayBytes;
        Assert.False(config.HasValidationIssues);
        Assert.Null(config.FieldErrors["limits_relay_bytes"]);

        config.CooldownCongestionWindowSeconds = 301;
        Assert.Equal("必须在 0–300 之间。", config.FieldErrors["cooldown_congestion_window_seconds"]);
        config.CooldownCongestionWindowSeconds = GatewayConfigDefaults.CooldownCongestionWindowSeconds;
        Assert.Null(config.FieldErrors["cooldown_congestion_window_seconds"]);

        // Messages follow the client language.
        config.Port = 0;
        using (Locale.Override(ClientLanguage.En))
        {
            config.NotifyLanguageChanged();
            Assert.Equal("Must be 1–65535.", config.FieldErrors["port"]);
        }

        config.NotifyLanguageChanged();
    }

    [Fact]
    public async Task PendingRestart_StaysUntilRestarted()
    {
        await using Harness h = await Harness.StartAsync(restartRequired: true);
        ConfigViewModel config = h.Shell.Config;
        await config.RefreshAsync();

        // The gateway's flag is not overwritten by comparing the draft with the saved configuration.
        Assert.True(config.RestartRequired);
        config.QueueSize = 9;
        Assert.True(config.RestartRequired);
        Assert.True(config.IsLocalGateway);
        Assert.True(config.CanLocalHotRestart);

        await config.HotRestartLocalAsync();
        Assert.Equal(1, h.Host.RestartCount);
        Assert.False(config.RestartRequired);
    }

    [Fact]
    public async Task ChangingThePassword_FromTheConfigPage_IsNotForced()
    {
        await using Harness h = await Harness.StartAsync();
        MainShellViewModel shell = h.Shell;
        await shell.NavigateToAsync(NavigationModule.Config);

        shell.Config.RequestNavigationCommand.Execute(NavigationModule.ChangePassword);
        await WaitForAsync(() => ReferenceEquals(shell.CurrentPage, shell.ChangePassword));
        ChangePasswordViewModel password = shell.ChangePassword;
        Assert.False(password.IsForced);
        Assert.False(shell.IsPasswordChangeLocked);
        Assert.Equal(Tr.ConfigTitle, password.ParentTitle);
        Assert.True(shell.NavigationItems.Single(static i => i.Module == NavigationModule.Config).IsSelected);

        // The current password of a local gateway is unknown, so that rule is left out.
        Assert.False(password.KnowsCurrentPassword);
        Assert.DoesNotContain(password.Rules, static r => r.Id == ChangePasswordViewModel.NotCurrentRuleId);
        Assert.Equal(4, password.Rules.Count);
        Assert.Equal("circle", password.Rules[0].Icon);

        password.NewPassword = "StrongDemoKey!2026";
        password.ConfirmPassword = "StrongDemoKey!2026";
        Assert.All(password.Rules, static r => Assert.Equal("checkmark_circle", r.Icon));
        await password.SubmitAsync();

        Assert.Equal("StrongDemoKey!2026", h.ChangedPassword);
        await WaitForAsync(() => ReferenceEquals(shell.CurrentPage, shell.Config));
        Assert.Contains(shell.Context.Notifications.Active, static n => n.Title == Tr.AdminPasswordChanged);

        // The breadcrumb leads back as well.
        shell.Config.RequestNavigationCommand.Execute(NavigationModule.ChangePassword);
        await WaitForAsync(() => ReferenceEquals(shell.CurrentPage, shell.ChangePassword));
        Assert.Equal(string.Empty, password.NewPassword);
        password.BackToConfigCommand.Execute(null);
        await WaitForAsync(() => ReferenceEquals(shell.CurrentPage, shell.Config));
    }

    [Fact]
    public async Task RememberedRemoteCredentials_AreTheCurrentPassword()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ws");
        await using var server = new MockAcpServer(serverT, static (_, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")), transportKind: "ws");
        await server.StartAsync();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await ctx.CredentialVault.SaveSecretAsync("credential-demo-r1", "OldDemoKey!2026");
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "r1",
            Name = "Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://gw.example.com/api/acp/v1",
            CredentialKey = "credential-demo-r1",
        });
        await ctx.Workspace.ConnectAsync("r1");
        await using var shell = new MainShellViewModel(ctx);

        await shell.NavigateToAsync(NavigationModule.ChangePassword);
        ChangePasswordViewModel password = shell.ChangePassword;
        await WaitForAsync(() => password.KnowsCurrentPassword);
        Assert.Contains(password.Rules, static r => r.Id == ChangePasswordViewModel.NotCurrentRuleId);

        password.NewPassword = "OldDemoKey!2026";
        password.ConfirmPassword = "OldDemoKey!2026";
        Assert.False(password.Rules.Single(static r => r.Id == ChangePasswordViewModel.NotCurrentRuleId).Satisfied);
        Assert.False(password.CanSubmit);
    }

    [Fact]
    public async Task ForcedChange_IsReleasedWhenTheGatewayDisconnects()
    {
        await using Harness h = await Harness.StartAsync(passwordChangeRequired: true);
        MainShellViewModel shell = h.Shell;
        ChangePasswordViewModel password = shell.ChangePassword;
        Assert.True(shell.IsPasswordChangeLocked);
        Assert.Same(password, shell.CurrentPage);
        Assert.True(password.IsForced);
        Assert.Null(password.ParentTitle);

        // The rules follow the client language.
        using (Locale.Override(ClientLanguage.En))
        {
            password.NotifyLanguageChanged();
            Assert.Equal("8–4096 characters", password.Rules[0].Description);
        }

        password.NotifyLanguageChanged();
        Assert.Equal("8–4096 个字符", password.Rules[0].Description);

        await password.DisconnectAsync();
        await WaitForAsync(() => !shell.IsPasswordChangeLocked);
        await WaitForAsync(() => ReferenceEquals(shell.CurrentPage, shell.WorkspaceConnect));
        Assert.False(password.IsForced);

        await shell.NavigateToAsync(NavigationModule.Accounts);
        Assert.Same(shell.Accounts, shell.CurrentPage);
    }

    [Fact]
    public async Task SparseDiffSave_OmitsUnchangedFieldsAndRedactedProxy_AndPreservesLoadedSnapshot()
    {
        await using Harness h = await Harness.StartAsync();
        ConfigViewModel config = h.Shell.Config;
        config.ApplyConfigView(new ConfigViewDto
        {
            Config = new GatewayConfigDto
            {
                DataDir = "/srv/demo",
                Port = 18451,
                Proxy = "http://***@proxy.example.com:8080",
                ApiKey = "***",
                CookieImportKey = "***",
                Limits = new LimitsDto { QueueSize = 16 },
            },
            ConfigFile = "/srv/demo/config.json",
        });

        Assert.True(config.HasConfiguredApiKey);
        Assert.True(config.HasConfiguredCookieImportKey);

        // Edit only an unrelated setting (QueueSize); redacted proxy and all unchanged fields must be omitted.
        config.QueueSize = 32;
        await config.SaveAsync();

        Assert.False(config.HasError, config.ErrorMessage);
        JsonElement rawPatch1 = Assert.Single(h.RawPatches);
        Assert.False(rawPatch1.TryGetProperty("proxy", out _));
        Assert.False(rawPatch1.TryGetProperty("port", out _));
        Assert.False(rawPatch1.TryGetProperty("api_key", out _));
        Assert.False(rawPatch1.TryGetProperty("cookie_import_key", out _));
        Assert.Equal(32, rawPatch1.GetProperty("limits").GetProperty("queue_size").GetInt32());
        Assert.False(rawPatch1.GetProperty("limits").TryGetProperty("object_bytes", out _));

        // Subsequent save with a different field must NOT resend queue_size (verifies _loadedConfig stayed complete).
        config.Port = 19000;
        await config.SaveAsync();

        Assert.False(config.HasError, config.ErrorMessage);
        Assert.Equal(2, h.RawPatches.Count);
        JsonElement rawPatch2 = h.RawPatches[1];
        Assert.Equal(19000, rawPatch2.GetProperty("port").GetInt32());
        Assert.False(rawPatch2.TryGetProperty("limits", out _));
        Assert.False(rawPatch2.TryGetProperty("proxy", out _));

        // Even if the user types a redacted proxy placeholder, BuildPatchDto refuses to emit it.
        config.Proxy = "socks5://***@other-proxy.example.com:1080";
        Assert.Null(config.BuildPatchDto().Proxy);
        config.Proxy = "***@other-proxy.example.com:1080";
        Assert.Null(config.BuildPatchDto().Proxy);

        // Valid credentials whose password merely ends with "***" are NOT redacted placeholders and MUST be sent.
        config.Proxy = "http://user:pass***@proxy.example.com:8080";
        Assert.Equal("http://user:pass***@proxy.example.com:8080", config.BuildPatchDto().Proxy);
    }

    [Fact]
    public async Task ExplicitSecretClear_EmitsEmptyStringAndResetsAfterSave()
    {
        await using Harness h = await Harness.StartAsync();
        ConfigViewModel config = h.Shell.Config;
        config.ApplyConfigView(new ConfigViewDto
        {
            Config = new GatewayConfigDto
            {
                DataDir = "/srv/demo",
                ApiKey = "***",
                CookieImportKey = "***",
            },
            ConfigFile = "/srv/demo/config.json",
        });

        Assert.True(config.HasConfiguredApiKey);
        Assert.True(config.HasConfiguredCookieImportKey);

        config.ClearApiKey = true;
        config.ClearCookieImportKey = true;
        await config.SaveAsync();

        Assert.False(config.HasError, config.ErrorMessage);
        JsonElement rawPatch = Assert.Single(h.RawPatches);
        Assert.Equal(string.Empty, rawPatch.GetProperty("api_key").GetString());
        Assert.Equal(string.Empty, rawPatch.GetProperty("cookie_import_key").GetString());
        Assert.False(config.ClearApiKey);
        Assert.False(config.ClearCookieImportKey);
        Assert.False(config.HasConfiguredApiKey);
        Assert.False(config.HasConfiguredCookieImportKey);
    }

    [Fact]
    public async Task LoggingConfig_LoadEditValidateAndSparsePatch_NeverRequiresRestart()
    {
        await using Harness h = await Harness.StartAsync();
        ConfigViewModel config = h.Shell.Config;
        config.ApplyConfigView(new ConfigViewDto
        {
            Config = new GatewayConfigDto
            {
                DataDir = "/srv/demo",
                Logging = new LoggingConfigDto
                {
                    Level = "info",
                    HttpAudit = "errors",
                    RotateMb = 8,
                    KeepFiles = 2,
                    MirrorToServiceLog = false,
                },
            },
            ConfigFile = "/srv/demo/config.json",
        });

        Assert.Equal("info", config.LoggingLevel);
        Assert.Equal("errors", config.LoggingHttpAudit);
        Assert.Equal(8, config.LoggingRotateMb);
        Assert.Equal(2, config.LoggingKeepFiles);
        Assert.False(config.LoggingMirrorToServiceLog);
        Assert.False(config.HasUnsavedChanges);
        Assert.False(config.DraftRequiresRestart);

        // Out-of-range values surface field errors under logging_*.
        config.LoggingRotateMb = 256;
        config.LoggingKeepFiles = 12;
        Assert.NotNull(config.FieldErrors["logging_rotate_mb"]);
        Assert.NotNull(config.FieldErrors["logging_keep_files"]);
        Assert.True(config.HasValidationIssues);

        // Valid hot-reloadable edits clear errors, track dirty count, and never require restart.
        config.LoggingRotateMb = 16;
        config.LoggingKeepFiles = 2; // reverted to loaded value
        config.LoggingLevel = "debug";
        config.LoggingMirrorToServiceLog = true;
        Assert.False(config.HasValidationIssues);
        Assert.True(config.HasUnsavedChanges);
        Assert.Equal(3, config.UnsavedChangeCount);
        Assert.False(config.DraftRequiresRestart);

        await config.SaveAsync();

        Assert.False(config.HasError, config.ErrorMessage);
        JsonElement rawPatch = Assert.Single(h.RawPatches);
        JsonElement loggingPatch = rawPatch.GetProperty("logging");
        Assert.Equal("debug", loggingPatch.GetProperty("level").GetString());
        Assert.Equal(16, loggingPatch.GetProperty("rotate_mb").GetInt32());
        Assert.True(loggingPatch.GetProperty("mirror_to_service_log").GetBoolean());
        Assert.False(loggingPatch.TryGetProperty("http_audit", out _));
        Assert.False(loggingPatch.TryGetProperty("keep_files", out _));
        Assert.False(config.HasUnsavedChanges);
        Assert.False(config.RestartRequired);
    }

    [Fact]
    public async Task BatchD4_NewFields_StructuredAliases_DirtyTracking_AndRevert_WorkEndToEnd()
    {
        await using Harness h = await Harness.StartAsync();
        ConfigViewModel config = h.Shell.Config;
        config.ApplyConfigView(new ConfigViewDto
        {
            Config = new GatewayConfigDto
            {
                DataDir = "/srv/demo",
                DefaultAccountBackend = "auto",
                BackendFailoverSeconds = 21600,
                ExposeSearchVariants = true,
                DefaultSafetyThreshold = "OFF",
                ModelAliases = new Dictionary<string, string> { ["fast"] = "gemini-2.5-flash" },
                Downloads = new DownloadsConfigDto { GithubMirror = string.Empty },
                Catalogs = new CatalogsConfigDto
                {
                    PricingUrl = GatewayConfigDefaults.PricingUrl,
                    QuotaUrl = GatewayConfigDefaults.QuotaUrl,
                },
            },
            ConfigFile = "/srv/demo/config.json",
        });

        Assert.False(config.HasUnsavedChanges);
        Assert.Equal(0, config.UnsavedChangeCount);
        Assert.False(config.DraftRequiresRestart);
        Assert.Single(config.ModelAliasRows);
        Assert.Equal("fast", config.ModelAliasRows[0].Alias);

        // Structured alias row validation (empty & duplicate).
        config.AddModelAliasCommand.Execute(null);
        Assert.True(config.HasUnsavedChanges);
        Assert.True(config.HasValidationIssues);
        Assert.NotNull(config.FieldErrors["model_aliases"]);
        Assert.True(config.ModelAliasRows[1].HasError);

        config.ModelAliasRows[1].Alias = "fast";
        config.ModelAliasRows[1].Target = "gemini-2.5-pro";
        Assert.True(config.HasValidationIssues);
        Assert.True(config.ModelAliasRows[1].HasError);

        config.ModelAliasRows[1].Alias = "pro";
        Assert.False(config.ModelAliasRows[1].HasError);
        Assert.False(config.HasValidationIssues);

        // Edit new D1/D2 fields (hot-reloadable only => DraftRequiresRestart stays false).
        config.DefaultAccountBackendIndex = 1; // spidermonkey
        config.BackendFailoverSeconds = 0;
        config.ApiOriginsText = "https://chat.example.com";
        config.ExposeSearchVariants = false;
        config.DefaultSafetyThresholdIndex = 5; // UNSET
        config.MaxContinuationRetries = 0;
        config.MaxConnections = 64;
        config.HttpReadSeconds = 45;
        config.AdmissionMemoryBytes = 128UL * 1024 * 1024;
        config.ToolRegistrySize = 2048;
        config.CooldownTermsSeconds = 1800;
        config.GithubMirror = "https://mirror.example.com/";
        config.PricingUrl = string.Empty; // offline mode
        config.QuotaUrl = string.Empty;
        config.ModelDefaultsJson = """{"*":{"generationConfig":{"temperature":0.4}}}""";

        Assert.True(config.HasUnsavedChanges);
        Assert.False(config.DraftRequiresRestart);
        Assert.False(config.HasValidationIssues);
        Assert.True(config.UnsavedChangeCount >= 15);

        // Editing a restart-sensitive field lights DraftRequiresRestart; reverting clears everything.
        config.Port = 19451;
        Assert.True(config.DraftRequiresRestart);
        config.RevertChangesCommand.Execute(null);
        Assert.False(config.HasUnsavedChanges);
        Assert.Equal(0, config.UnsavedChangeCount);
        Assert.False(config.DraftRequiresRestart);
        Assert.Equal(GatewayConfigDefaults.Port, config.Port);
        Assert.Single(config.ModelAliasRows);

        // Apply a subset of new settings and save sparse diff.
        config.DefaultAccountBackend = "spidermonkey";
        config.ApiOriginsText = "*";
        config.PricingUrl = string.Empty;
        config.MaxContinuationRetries = 0;
        config.ModelDefaultsJson = """{"*":{"generationConfig":{"temperature":0.5}}}""";
        config.AddModelAliasCommand.Execute(null);
        config.ModelAliasRows[1].Alias = "smart";
        config.ModelAliasRows[1].Target = "gemini-2.5-pro(high)";

        await config.SaveAsync();
        Assert.False(config.HasError, config.ErrorMessage);
        Assert.False(config.HasUnsavedChanges);
        Assert.Equal(0, config.UnsavedChangeCount);

        GatewayConfigDto patch = Assert.Single(h.Patches);
        Assert.Equal("spidermonkey", patch.DefaultAccountBackend);
        Assert.Equal(["*"], patch.ApiOrigins);
        Assert.Equal(string.Empty, patch.Catalogs!.PricingUrl);
        Assert.Null(patch.Catalogs.QuotaUrl);
        Assert.Equal(0, patch.Limits!.MaxContinuationRetries);
        Assert.Equal("gemini-2.5-pro(high)", patch.ModelAliases!["smart"]);
        Assert.True(patch.ModelDefaults!.ContainsKey("*"));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>A local gateway with a configuration, recording saved patches and password changes.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly List<GatewayConfigDto> _patches = [];
        private readonly List<JsonElement> _rawPatches = [];
        private MockAcpServer? _server;

        public MainShellViewModel Shell { get; private set; } = null!;
        public FakeGatewayProcessHost Host { get; private set; } = null!;
        public string? ChangedPassword { get; private set; }

        public List<GatewayConfigDto> Patches
        {
            get
            {
                lock (_patches)
                {
                    return [.. _patches];
                }
            }
        }

        public List<JsonElement> RawPatches
        {
            get
            {
                lock (_rawPatches)
                {
                    return [.. _rawPatches];
                }
            }
        }

        public static async Task<Harness> StartAsync(bool restartRequired = false, bool passwordChangeRequired = false)
        {
            var harness = new Harness();
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            harness._server = new MockAcpServer(serverT, (method, p, _, _) =>
            {
                AcpRpcResponseEnvelope response = method switch
                {
                    AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                    {
                        Config = new GatewayConfigDto { DataDir = "/srv/demo", Limits = new LimitsDto { ObjectBytes = 64UL * 1024 * 1024 } },
                        ConfigFile = "/srv/demo/config.json",
                        RestartRequired = restartRequired,
                    }, AcpJsonContext.Default.ConfigViewDto),
                    AcpMethods.ConfigPatch => harness.RecordPatch(p),
                    AcpMethods.AuthChangePassword => harness.RecordPassword(p),
                    _ => MockAcpServer.OkJson("{}"),
                };
                return Task.FromResult<AcpRpcResponseEnvelope?>(response);
            }, passwordChangeRequired: passwordChangeRequired);
            await harness._server.StartAsync();

            var (ctx, _, _, _, _, host) = TestContextFactory.Create((_, _) => clientT);
            harness.Host = host;
            harness.Shell = new MainShellViewModel(ctx);
            await harness.Shell.WorkspaceConnect.AttachLocalIpcAsync();
            return harness;
        }

        private AcpRpcResponseEnvelope RecordPatch(JsonElement? p)
        {
            JsonElement rawPatch = p!.Value.GetProperty("patch").Clone();
            GatewayConfigDto patch = rawPatch.Deserialize(AcpJsonContext.Default.GatewayConfigDto)!;
            lock (_patches)
            {
                _patches.Add(patch);
            }

            lock (_rawPatches)
            {
                _rawPatches.Add(rawPatch);
            }

            return MockAcpServer.Ok(new ConfigSavedDto { Saved = true, Applied = true }, AcpJsonContext.Default.ConfigSavedDto);
        }

        private AcpRpcResponseEnvelope RecordPassword(JsonElement? p)
        {
            ChangedPassword = p is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("password", out JsonElement v) ? v.GetString() : null;
            return MockAcpServer.Ok(new ChangePasswordResponse { Changed = true }, AcpJsonContext.Default.ChangePasswordResponse);
        }

        public async ValueTask DisposeAsync()
        {
            await Shell.DisposeAsync();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }
    }
}
