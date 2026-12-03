// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Android.Platform;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;

namespace Ais2Api.Client.Android;

/// <summary>
/// Launcher activity hosting the shared Avalonia shell. App builder setup lives in
/// <see cref="AndroidApp"/>; the activity only asks for the Android 13+ notification permission.
/// </summary>
[Activity(
    Label = "@string/app_name",
    Theme = "@style/Ais2ApiTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.UiMode
        | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout)]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AndroidSystemIntegration.RequestNotificationPermissionIfNeeded(this);
    }

    protected override void OnStart()
    {
        base.OnStart();
        AndroidVisibilityTracker.Shared.OnActivityStarted();
    }

    protected override void OnStop()
    {
        AndroidVisibilityTracker.Shared.OnActivityStopped();
        base.OnStop();
    }
}
