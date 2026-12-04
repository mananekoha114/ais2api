// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>One part of the bundle in the export dialog and what was collected for it.</summary>
public sealed record DiagnosticsBundleSectionRow(string Label, string Status);

/// <summary>
/// The "export diagnostics" dialog. It collects the bundle as it opens, with or without a connection,
/// then saves the zip (primary button) or copies the summary for a chat message.
/// </summary>
public sealed partial class DiagnosticsBundleDialogViewModel : ObservableObject, IDialogContent
{
    private readonly UiAppContext _context;
    private readonly DiagnosticsBundleService _service;
    private DiagnosticsBundleMaterial? _material;

    public DiagnosticsBundleDialogViewModel(UiAppContext context, DiagnosticsBundleService? service = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _service = service ?? new DiagnosticsBundleService(context);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    [NotifyCanExecuteChangedFor(nameof(CopySummaryCommand))]
    private bool _isPreparing = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    [NotifyPropertyChangedFor(nameof(CanClose))]
    private bool _isSaving;

    /// <summary>Whether the ends of the gateway's logs go into the zip; on by default.</summary>
    [ObservableProperty]
    private bool _includeLogs = true;

    /// <summary>The user's description of the problem, written into the zip as is.</summary>
    [ObservableProperty]
    private string _description = string.Empty;

    public ObservableCollection<DiagnosticsBundleSectionRow> Sections { get; } = [];

    /// <summary>What was collected; null until <see cref="PrepareAsync"/> finished.</summary>
    public DiagnosticsBundleMaterial? Material => _material;

    public bool CanSubmit => !IsPreparing && !IsSaving && _material is not null;

    public string? SubmitText => Tr.SaveBundle;

    public bool CanClose => !IsSaving;

    /// <summary>Opens the dialog and collects the bundle while it shows.</summary>
    public static async Task ShowAsync(UiAppContext context)
    {
        var dialog = new DiagnosticsBundleDialogViewModel(context);
        using var cancel = new CancellationTokenSource();
        Task prepare = dialog.PrepareAsync(cancel.Token);
        try
        {
            await context.Dialogs.ShowAsync(new DialogRequest(Tr.ExportDiagnostics, string.Empty)
            {
                Content = dialog,
                PrimaryText = Tr.SaveBundle,
                CloseText = Tr.Cancel,
                IsWide = true,
            }).ConfigureAwait(false);
        }
        finally
        {
            await cancel.CancelAsync().ConfigureAwait(false);
            try
            {
                await prepare.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Closed before collecting finished.
            }
        }
    }

    /// <summary>Collects every part of the bundle; call it on the UI thread.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        DiagnosticsBundleMaterial material = await _service.CollectAsync(cancellationToken).ConfigureAwait(false);
        _context.Dispatcher.Post(() =>
        {
            _material = material;
            Sections.Clear();
            foreach (DiagnosticsBundleSectionRow row in BuildRows(material))
            {
                Sections.Add(row);
            }

            OnPropertyChanged(nameof(Material));
            IsPreparing = false;
        });
    }

    public async Task<bool> SubmitAsync()
    {
        if (_material is not { } material)
        {
            return false;
        }

        IsSaving = true;
        try
        {
            byte[] zip = _service.BuildZip(material, IncludeLogs, Description);
            bool saved = await _context.Files.SaveBytesAsync(
                    Tr.ExportDiagnostics,
                    DiagnosticsBundleService.FileName(material.CollectedAt),
                    "zip",
                    zip)
                .ConfigureAwait(false);
            if (!saved)
            {
                // The file picker was cancelled; the dialog stays open.
                return false;
            }

            _context.Notifications.Notify(NotificationSeverity.Success, Tr.DiagnosticsBundleSaved, GatewayFormatters.FormatBytes((ulong)zip.Length));
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _context.Diagnostics.RecordException("diagnostics", "bundle_save_failed", ex);
            _context.Notifications.Notify(NotificationSeverity.Error, Tr.ExportDiagnostics, ex.Message);
            return false;
        }
        finally
        {
            _context.Dispatcher.Post(() => IsSaving = false);
        }
    }

    /// <summary>The summary for "Copy summary"; empty until collected.</summary>
    public string BuildSummary() => _material is { } material ? _service.BuildSummary(material, Description) : string.Empty;

    [RelayCommand(CanExecute = nameof(CanCopySummary))]
    private async Task CopySummaryAsync()
    {
        string summary = BuildSummary();
        if (summary.Length == 0)
        {
            return;
        }

        await _context.SystemIntegration.CopyTextAsync(summary).ConfigureAwait(false);
        _context.Notifications.Notify(NotificationSeverity.Success, Tr.SummaryCopied, string.Empty);
    }

    private bool CanCopySummary() => !IsPreparing && _material is not null;

    private static IEnumerable<DiagnosticsBundleSectionRow> BuildRows(DiagnosticsBundleMaterial material)
    {
        string report = material.GatewayReportStatus == "ok"
            ? material.GatewayReportSource == DiagnosticsReportSource.LocalCli ? Tr.BundleViaLocalCli : Tr.BundleViaConnection
            : DiagnosticsBundleService.StatusText(material.GatewayReportStatus, material.GatewayReportError);
        yield return new DiagnosticsBundleSectionRow(Tr.BundleGatewayReport, report);
        yield return new DiagnosticsBundleSectionRow(Tr.BundleClientRecords, Tr.BundleRecordCounts(material.EventLines.Count, material.CrashReports.Count));

        DiagnosticsLogExcerpt service = material.ServiceLog;
        DiagnosticsLogExcerpt browser = material.BrowserLog;
        string logs = service.Status == "ok" || browser.Status == "ok"
            ? Tr.BundleLogCounts(service.Lines.Count, browser.Lines.Count)
            : DiagnosticsBundleService.StatusText(service.Status, service.Error);
        yield return new DiagnosticsBundleSectionRow(Tr.BundleLogExcerpts, logs);
        yield return new DiagnosticsBundleSectionRow(Tr.BundleEnvironment, Tr.BundleCollected);
    }
}
