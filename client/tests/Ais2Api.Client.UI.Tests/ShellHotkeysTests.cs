// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class ShellHotkeysUnitTests
{
    [Theory]
    [InlineData(KeyModifiers.Control, "K", "Ctrl+K")]
    [InlineData(KeyModifiers.Control, "1", "Ctrl+1")]
    [InlineData(KeyModifiers.Control, ",", "Ctrl+,")]
    [InlineData(KeyModifiers.Meta, "K", "⌘K")]
    [InlineData(KeyModifiers.Meta, "1", "⌘1")]
    [InlineData(KeyModifiers.Meta, ",", "⌘,")]
    public void FormatCommandShortcut_MatchesPlatformModifier(KeyModifiers modifiers, string key, string expected)
    {
        Assert.Equal(expected, ShellHotkeys.FormatCommandShortcut(modifiers, key));
    }

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Meta)]
    public async Task CreateBindings_MapsPlatformModifiersAcrossAll16Shortcuts(KeyModifiers cmd)
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."));
        await using var shell = new MainShellViewModel(ctx);

        IReadOnlyList<KeyBinding> bindings = ShellHotkeys.CreateBindings(() => shell, static () => null, cmd);
        Assert.Equal(16, bindings.Count);

        Assert.Contains(bindings, b => b.Gesture.Key == Key.K && b.Gesture.KeyModifiers == cmd);
        for (int i = 0; i < 9; i++)
        {
            Key digit = (Key)((int)Key.D1 + i);
            Assert.Contains(bindings, b => b.Gesture.Key == digit && b.Gesture.KeyModifiers == cmd);
        }

        Assert.Contains(bindings, b => b.Gesture.Key == Key.OemComma && b.Gesture.KeyModifiers == cmd);
        Assert.Contains(bindings, b => b.Gesture.Key == Key.F5 && b.Gesture.KeyModifiers == KeyModifiers.None);
        Assert.Contains(bindings, b => b.Gesture.Key == Key.R && b.Gesture.KeyModifiers == cmd);
        Assert.Contains(bindings, b => b.Gesture.Key == Key.F && b.Gesture.KeyModifiers == cmd);
        Assert.Contains(bindings, b => b.Gesture.Key == Key.Escape && b.Gesture.KeyModifiers == KeyModifiers.None);
        Assert.Contains(bindings, b => b.Gesture.Key == Key.Left && b.Gesture.KeyModifiers == KeyModifiers.Alt);
    }

    [Fact]
    public async Task NavigationShortcuts_CoverAll10PagesAndBlockUnderPasswordLock()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."));
        await using var shell = new MainShellViewModel(ctx);

        NavigationModule[] expectedByIndex =
        [
            NavigationModule.DashboardQueue,
            NavigationModule.Accounts,
            NavigationModule.Models,
            NavigationModule.Keys,
            NavigationModule.Stats,
            NavigationModule.Logs,
            NavigationModule.Config,
            NavigationModule.Diagnostics,
            NavigationModule.WorkspaceConnect,
        ];

        for (int i = 1; i <= 9; i++)
        {
            await shell.NavigateByShortcutIndexAsync(i);
            Assert.Equal(expectedByIndex[i - 1], shell.CurrentPage.Module);
        }

        await shell.NavigateToSettingsByShortcutAsync();
        Assert.Equal(NavigationModule.Settings, shell.CurrentPage.Module);

        // Forced password lock blocks navigation shortcuts.
        await shell.NavigateToAsync(NavigationModule.ChangePassword);
        shell.ChangePassword.Configure(forced: true);
        shell.IsPasswordChangeLocked = true;

        await shell.NavigateByShortcutIndexAsync(1);
        Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);
        await shell.NavigateToSettingsByShortcutAsync();
        Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);
    }

    [Fact]
    public async Task AllRefreshableModules_RespondToRefreshCurrentPage()
    {
        int modelsCatalogCalls = 0;
        int accountsListCalls = 0;
        int fingerprintCalls = 0;
        int statusCalls = 0;

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, _, _, _) => Task.FromResult<AcpRpcResponseEnvelope?>(method switch
        {
            AcpMethods.DomainStatus => MockAcpServer.Ok(new StatusDto { Version = $"1.0.{Interlocked.Increment(ref statusCalls)}", Running = true }, AcpJsonContext.Default.StatusDto),
            AcpMethods.ModelsCatalog => IncrementAndReturn(ref modelsCatalogCalls, """{"models":[],"source":"cache"}"""),
            AcpMethods.AccountsList => IncrementAndReturn(ref accountsListCalls, """{"accounts":[{"id":"acc-1","email":"demo@example.com"}]}"""),
            AcpMethods.AccountsActive => MockAcpServer.Ok(new RotationDto { Accounts = [] }, AcpJsonContext.Default.RotationDto),
            AcpMethods.AccountsFingerprint => IncrementAndReturn(ref fingerprintCalls, """{"seed":42,"identity":"firefox","platform":"windows","backend":"auto","effective_backend":"spidermonkey","effective_timezone":"UTC","effective_locale":"en-US","host_timezone":"UTC","host_locale":"en-US","spidermonkey_available":true}"""),
            _ => MockAcpServer.OkJson("{}"),
        }));
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);

        // Verify all 10 top-level modules implement IRefreshable.
        Assert.IsAssignableFrom<IRefreshable>(shell.DashboardQueue);
        Assert.IsAssignableFrom<IRefreshable>(shell.Accounts);
        Assert.IsAssignableFrom<IRefreshable>(shell.Models);
        Assert.IsAssignableFrom<IRefreshable>(shell.Keys);
        Assert.IsAssignableFrom<IRefreshable>(shell.Stats);
        Assert.IsAssignableFrom<IRefreshable>(shell.Logs);
        Assert.IsAssignableFrom<IRefreshable>(shell.Config);
        Assert.IsAssignableFrom<IRefreshable>(shell.Diagnostics);
        Assert.IsAssignableFrom<IRefreshable>(shell.WorkspaceConnect);
        Assert.IsAssignableFrom<IRefreshable>(shell.Settings);

        await shell.WorkspaceConnect.AttachLocalIpcAsync("/tmp/ais2api-ui-test/data");
        await shell.NavigateToAsync(NavigationModule.Models);
        int modelsBefore = Volatile.Read(ref modelsCatalogCalls);
        int statusBefore = Volatile.Read(ref statusCalls);

        await shell.RefreshCurrentPageAsync();
        Assert.True(Volatile.Read(ref modelsCatalogCalls) > modelsBefore);
        Assert.True(Volatile.Read(ref statusCalls) > statusBefore);

        // Accounts list refresh via IRefreshable.
        await shell.NavigateToAsync(NavigationModule.Accounts);
        int accountsBefore = Volatile.Read(ref accountsListCalls);
        await shell.RefreshCurrentPageAsync();
        Assert.True(Volatile.Read(ref accountsListCalls) > accountsBefore);

        // Accounts details subpage also reloads the selected account's fingerprint.
        shell.Accounts.OpenDetailsCommand.Execute(Assert.Single(shell.Accounts.Accounts));
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!shell.Accounts.HasFingerprint && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(shell.Accounts.HasFingerprint);
        int fpBefore = Volatile.Read(ref fingerprintCalls);
        await shell.RefreshCurrentPageAsync();
        Assert.True(Volatile.Read(ref fingerprintCalls) > fpBefore);

        // Modal dialog disables refresh.
        Task<DialogResult> dialog = shell.ShowDialogAsync(new DialogRequest("Busy", "Wait"));
        Assert.False(shell.CanRefreshCurrentPage);
        shell.CancelModal();
        await dialog;

        static AcpRpcResponseEnvelope IncrementAndReturn(ref int counter, string json)
        {
            Interlocked.Increment(ref counter);
            return MockAcpServer.OkJson(json);
        }
    }

    [Fact]
    public async Task VoluntaryChangePassword_SupportsCanGoBackAndTryGoBackToConfig()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."));
        await using var shell = new MainShellViewModel(ctx);

        var canGoBackEvents = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainShellViewModel.CanGoBack))
            {
                canGoBackEvents++;
            }
        };

        await shell.NavigateToAsync(NavigationModule.ChangePassword);
        Assert.False(shell.ChangePassword.IsForced);
        Assert.True(shell.CanGoBack);

        // Forced mode disables CanGoBack and raises PropertyChanged.
        canGoBackEvents = 0;
        shell.ChangePassword.Configure(forced: true);
        Assert.False(shell.CanGoBack);
        Assert.True(canGoBackEvents > 0);
        Assert.False(shell.TryGoBack());

        // Switching back to voluntary mode restores CanGoBack and TryGoBack navigates to Config.
        canGoBackEvents = 0;
        shell.ChangePassword.Configure(forced: false);
        Assert.True(shell.CanGoBack);
        Assert.True(canGoBackEvents > 0);
        Assert.True(shell.TryGoBack());
        Assert.Equal(NavigationModule.Config, shell.CurrentPage.Module);
    }
}

[Collection(HeadlessCollection.Name)]
public sealed class ShellHotkeysHeadlessTests(HeadlessSessionFixture fixture)
{
    [Fact]
    public Task CtrlF_FocusesPageSearchBoxAcrossPagesAndAfterLanguageRebuild() =>
        fixture.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Locale.Set(ClientLanguage.ZhCn);

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Not used."),
                dialogs: new AvaloniaDialogService(),
                dispatcher: new AvaloniaUiDispatcher());
            await using var shell = new MainShellViewModel(ctx);
            var window = new MainWindow(shell) { Width = 1280, Height = 800 };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                KeyModifiers cmd = ShellHotkeys.ResolveCommandModifiers();

                // AccountsView: Ctrl/Cmd+F focuses PageSearchBox.
                await shell.NavigateToAsync(NavigationModule.Accounts);
                Pump(window);
                window.KeyPressQwerty(PhysicalKey.F, ToRawModifiers(cmd));
                Pump(window);
                AssertFocusedSearchBox(window, "PageSearchBox");

                // ModelsView: Ctrl/Cmd+F focuses PageSearchBox.
                await shell.NavigateToAsync(NavigationModule.Models);
                Pump(window);
                window.KeyPressQwerty(PhysicalKey.F, ToRawModifiers(cmd));
                Pump(window);
                AssertFocusedSearchBox(window, "PageSearchBox");

                // LogsView: Ctrl/Cmd+F focuses PageSearchBox.
                await shell.NavigateToAsync(NavigationModule.Logs);
                Pump(window);
                window.KeyPressQwerty(PhysicalKey.F, ToRawModifiers(cmd));
                Pump(window);
                AssertFocusedSearchBox(window, "PageSearchBox");

                // Switch language (rebuilds Host.Shell) and verify Ctrl/Cmd+F still routes to the new Shell!
                MainShellView oldShellView = window.ShellView;
                Locale.Set(ClientLanguage.En);
                Pump(window);
                Assert.NotSame(oldShellView, window.ShellView);

                window.KeyPressQwerty(PhysicalKey.F, ToRawModifiers(cmd));
                Pump(window);
                AssertFocusedSearchBox(window, "PageSearchBox");

                // With CommandPalette open, Ctrl/Cmd+F focuses CommandPaletteInput instead.
                window.KeyPressQwerty(PhysicalKey.K, ToRawModifiers(cmd));
                Pump(window);
                Assert.True(shell.IsCommandPaletteOpen);

                window.KeyPressQwerty(PhysicalKey.F, ToRawModifiers(cmd));
                Pump(window);
                AssertFocusedSearchBox(window, "CommandPaletteInput");
            }
            finally
            {
                window.Close();
                Locale.Set(ClientLanguage.ZhCn);
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task EscapeAndAltLeft_FollowOverlayAndSubPagePriorityOrder() =>
        fixture.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Locale.Set(ClientLanguage.ZhCn);

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Not used."),
                dialogs: new AvaloniaDialogService(),
                dispatcher: new AvaloniaUiDispatcher());
            await using var shell = new MainShellViewModel(ctx);
            var window = new MainWindow(shell) { Width = 800, Height = 700 };
            try
            {
                window.Show();
                Pump(window);

                // Navigate to voluntary ChangePassword (which supports back to Config).
                await shell.NavigateToAsync(NavigationModule.ChangePassword);
                Pump(window);
                Assert.True(shell.CanGoBack);

                // 1. Open compact pane overlay, then open command palette -> palette closes pane overlay.
                shell.TogglePaneCommand.Execute(null);
                Pump(window);
                Assert.True(shell.IsPaneOverlayOpen);

                // Alt+Left must NOT navigate back while pane overlay is open.
                window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Pump(window);
                Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);
                Assert.True(shell.IsPaneOverlayOpen);

                // Escape closes pane overlay first (does not leave ChangePassword yet).
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Pump(window);
                Assert.False(shell.IsPaneOverlayOpen);
                Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);

                // 2. Open command palette -> Escape closes palette without navigating back.
                shell.OpenCommandPalette();
                Pump(window);
                Assert.True(shell.IsCommandPaletteOpen);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Pump(window);
                Assert.False(shell.IsCommandPaletteOpen);
                Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);

                // 3. Open modal dialog -> Escape closes modal without navigating back.
                Task<DialogResult> dialog = shell.ShowDialogAsync(new DialogRequest("Confirm", "Detail"));
                Pump(window);
                Assert.True(shell.IsModalOpen);
                Assert.True(window.ShellView.TryHandleEscape());
                await dialog;
                Pump(window);
                Assert.False(shell.IsModalOpen);
                Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);

                // 4. With no overlay open, Escape navigates back from voluntary ChangePassword to Config.
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Pump(window);
                Assert.Equal(NavigationModule.Config, shell.CurrentPage.Module);

                // 5. Re-enter voluntary ChangePassword and verify Alt+Left also returns to Config.
                await shell.NavigateToAsync(NavigationModule.ChangePassword);
                Pump(window);
                window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Pump(window);
                Assert.Equal(NavigationModule.Config, shell.CurrentPage.Module);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }, CancellationToken.None);

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertFocusedSearchBox(Window window, string expectedName)
    {
        IInputElement? focused = window.FocusManager?.GetFocusedElement();
        TextBox? box = focused as TextBox ?? (focused as Visual)?.FindAncestorOfType<TextBox>();
        Assert.NotNull(box);
        Assert.Equal(expectedName, box.Name);
    }

    private static RawInputModifiers ToRawModifiers(KeyModifiers modifiers)
    {
        RawInputModifiers raw = RawInputModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            raw |= RawInputModifiers.Control;
        }

        if (modifiers.HasFlag(KeyModifiers.Meta))
        {
            raw |= RawInputModifiers.Meta;
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            raw |= RawInputModifiers.Alt;
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            raw |= RawInputModifiers.Shift;
        }

        return raw;
    }
}
