// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Localization;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using AndroidContext = Android.Content.Context;
using AndroidUri = Android.Net.Uri;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Android platform system integration providing clipboard access, Android 13+ notification
/// permission handling, and battery optimization exemption checks/requests.
/// </summary>
public sealed class AndroidSystemIntegration : ISystemIntegration
{
    public const string AlertsChannelId = "ais2api_alerts";
    public const int NotificationPermissionRequestCode = 18452;

    private readonly AndroidContext _context;
    private int _nextNotificationId = 20000;

    public AndroidSystemIntegration(AndroidContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context.ApplicationContext ?? context;
        EnsureAlertsChannel();
        Locale.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        EnsureAlertsChannel();
    }

    private void EnsureAlertsChannel()
    {
        if (_context.GetSystemService(AndroidContext.NotificationService) is not NotificationManager nm)
        {
            return;
        }

        using var channel = new NotificationChannel(AlertsChannelId, Tr.AlertsChannelName, NotificationImportance.Default)
        {
            Description = Tr.AlertsChannelDescription,
        };
        nm.CreateNotificationChannel(channel);
    }

    public bool SupportsTray => false;
    public bool SupportsAutoStart => false;
    public bool SupportsBatteryOptimizationGuide => true;

    public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);

    public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException(Tr.AndroidNoAutoStart);

    public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            _context.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            return ValueTask.FromResult(false);
        }

        if (_context.GetSystemService(AndroidContext.NotificationService) is not NotificationManager nm)
        {
            return ValueTask.FromResult(false);
        }

        EnsureAlertsChannel();

        using var launchIntent = new Intent(_context, typeof(MainActivity));
        launchIntent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        using PendingIntent? contentIntent = PendingIntent.GetActivity(
            _context,
            0,
            launchIntent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        using var builder = new Notification.Builder(_context, AlertsChannelId)
            .SetSmallIcon(Resource.Drawable.ic_stat_gateway)
            .SetContentTitle(title)
            .SetContentText(message)
            .SetAutoCancel(true);

        if (contentIntent is not null)
        {
            builder.SetContentIntent(contentIntent);
        }

        int id = Interlocked.Increment(ref _nextNotificationId);
        nm.Notify(id, builder.Build());
        return ValueTask.FromResult(true);
    }

    public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException(Tr.AndroidCannotOpenPrivateFolder);

    public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (_context.GetSystemService(AndroidContext.ClipboardService) is ClipboardManager clipboard)
        {
            using ClipData? clip = ClipData.NewPlainText("ais2api", text ?? string.Empty);
            if (clip is not null)
            {
                clipboard.PrimaryClip = clip;
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> IsIgnoringBatteryOptimizationsAsync(CancellationToken cancellationToken = default)
    {
        if (_context.GetSystemService(AndroidContext.PowerService) is PowerManager pm &&
            !string.IsNullOrWhiteSpace(_context.PackageName))
        {
            return ValueTask.FromResult(pm.IsIgnoringBatteryOptimizations(_context.PackageName));
        }

        return ValueTask.FromResult(false);
    }

    public ValueTask RequestIgnoreBatteryOptimizationsAsync(CancellationToken cancellationToken = default)
    {
        string? packageName = _context.PackageName;
        try
        {
            var intent = new Intent(Settings.ActionRequestIgnoreBatteryOptimizations);
            if (!string.IsNullOrWhiteSpace(packageName))
            {
                intent.SetData(AndroidUri.Parse($"package:{packageName}"));
            }

            intent.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(intent);
        }
        catch
        {
            // Some OEM ROMs block the direct request intent; fall back to the system battery optimization list.
            var fallback = new Intent(Settings.ActionIgnoreBatteryOptimizationSettings);
            fallback.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(fallback);
        }

        return ValueTask.CompletedTask;
    }

    public static void RequestNotificationPermissionIfNeeded(Activity activity)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return;
        }

        if (activity.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            activity.RequestPermissions([Manifest.Permission.PostNotifications], NotificationPermissionRequestCode);
        }
    }
}
