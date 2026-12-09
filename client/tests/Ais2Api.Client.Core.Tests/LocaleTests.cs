// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Validation;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

/// <summary>Tests that change the app's language run alone, so no other test sees English by surprise.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocaleStateCollection
{
    public const string Name = "Locale state";
}

[Collection(LocaleStateCollection.Name)]
public sealed class LocaleTests
{
    private static string Ready() =>
        GatewayFormatters.DescribeHealth(GatewayLinkState.Connected, new StatusDto { Ready = true }).Text;

    [Theory]
    [InlineData("zh-CN", ClientLanguage.ZhCn)]
    [InlineData("zh-TW", ClientLanguage.ZhCn)]
    [InlineData("zh-Hans", ClientLanguage.ZhCn)]
    [InlineData("zh", ClientLanguage.ZhCn)]
    [InlineData("en-US", ClientLanguage.En)]
    [InlineData("ja-JP", ClientLanguage.En)]
    [InlineData("", ClientLanguage.En)]
    public void FromCulture_MapsChineseCulturesToChineseAndTheRestToEnglish(string culture, ClientLanguage expected) =>
        Assert.Equal(expected, Locale.FromCulture(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Resolve_FollowsThePreferenceOrTheSystem()
    {
        Assert.Equal(ClientLanguage.ZhCn, Locale.Resolve(LanguagePreference.ZhCn));
        Assert.Equal(ClientLanguage.En, Locale.Resolve(LanguagePreference.En));
        Assert.Equal(Locale.DetectSystem(), Locale.Resolve(LanguagePreference.System));
    }

    [Fact]
    public void Set_SwitchesTextsAndUiCulture_AndRaisesChangedOnlyOnChange()
    {
        int raised = 0;
        EventHandler handler = (_, _) => raised++;
        Locale.Changed += handler;
        try
        {
            Assert.Equal("就绪", Ready());

            Locale.Set(ClientLanguage.En);
            Assert.Equal(ClientLanguage.En, Locale.Current);
            Assert.True(Locale.IsEnglish);
            Assert.Equal("Ready", Ready());
            Assert.Equal("en-US", CultureInfo.CurrentUICulture.Name);
            Assert.Equal("en-US", CultureInfo.DefaultThreadCurrentUICulture?.Name);
            Assert.Equal("en-US", Locale.Culture.Name);
            Assert.Equal(1, raised);

            Locale.Set(LanguagePreference.En);
            Assert.Equal(1, raised);

            Locale.Set(LanguagePreference.ZhCn);
            Assert.Equal(2, raised);
            Assert.Equal("就绪", Ready());
            Assert.Equal("zh-CN", CultureInfo.CurrentUICulture.Name);

            // Numbers stay invariant in both languages.
            Locale.Set(ClientLanguage.En);
            Assert.Equal("1,284", GatewayFormatters.FormatNumber(1284));
        }
        finally
        {
            Locale.Changed -= handler;
            Locale.Set(ClientLanguage.ZhCn);
        }
    }

    [Fact]
    public async Task Override_AppliesToTheCurrentFlowOnly_AndNests()
    {
        Assert.Equal("就绪", Ready());
        using (Locale.Override(ClientLanguage.En))
        {
            Assert.Equal("Ready", Ready());
            await Task.Yield();
            Assert.Equal("Ready", Ready());

            using (Locale.Override(ClientLanguage.ZhCn))
            {
                Assert.Equal("就绪", Ready());
            }

            Assert.Equal("Ready", Ready());

            // A flow that does not inherit the override sees the app's language.
            Task<string> elsewhere;
            using (ExecutionContext.SuppressFlow())
            {
                elsewhere = Task.Run(Ready);
            }

            Assert.Equal("就绪", await elsewhere);
        }

        Assert.Equal("就绪", Ready());
        Assert.Equal("1 model", Locale.Plural(1, "model"));
        Assert.Equal("1,234 models", Locale.Plural(1234, "model"));
        Assert.Equal("2 retries", Locale.Plural(2, "retry", "retries"));

        var text = new LocalizedText("无限期", "Indefinite");
        Assert.Equal("无限期", text.Value);
        using (Locale.Override(ClientLanguage.En))
        {
            Assert.Equal("Indefinite", text.ToString());
        }
    }

    [Fact]
    public void PasswordRulesAndForegroundNotification_HaveEnglishTexts()
    {
        using IDisposable english = Locale.Override(ClientLanguage.En);

        PasswordValidationResult result = PasswordValidator.Validate("short", "other", "admin");
        Assert.Equal(
            ["8–4096 characters", "Visible ASCII characters only, no spaces", "Not the default password admin", "Different from the current password", "Both entries match"],
            result.Rules.Select(static rule => rule.Description));

        GatewayNotificationContent starting = GatewayNotificationFormatter.Format(null, isRunning: false);
        Assert.Equal(new GatewayNotificationContent("ais2api local gateway", "Starting the local gateway…"), starting);
        GatewayNotificationContent busy = GatewayNotificationFormatter.Format("http://127.0.0.1:18451/", isRunning: true, activeRequests: 2, queuedRequests: 1, activeAccountLabel: "Demo");
        Assert.Equal("127.0.0.1:18451 · Generating 2 · queued 1 · Demo", busy.Body);
    }

    [Fact]
    public void CultureFor_FallsBackToInvariantCulture_WhenIcuCultureIsUnavailable()
    {
        CultureInfo enFallback = Locale.CultureFor(ClientLanguage.En, static name => throw new CultureNotFoundException(name));
        CultureInfo zhFallback = Locale.CultureFor(ClientLanguage.ZhCn, static name => throw new CultureNotFoundException(name));

        Assert.Equal(CultureInfo.InvariantCulture, enFallback);
        Assert.Equal(CultureInfo.InvariantCulture, zhFallback);
    }
}
