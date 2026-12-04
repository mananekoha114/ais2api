// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// The "import accounts" dialog: Cookie or storage state input, imported directly or verified first
/// (the backend confirms the Google identity in a browser). Shown as the content of a ContentDialog;
/// the dialog's primary button submits and closes it once the import succeeds.
/// </summary>
public sealed partial class AccountImportViewModel : ObservableObject, IDialogContent
{
    /// <summary>Largest credential file read into the form.</summary>
    public const int MaxFileLength = 1024 * 1024;

    private readonly UiAppContext _context;
    private readonly Func<AcpSessionClient?> _session;
    private readonly Func<Task> _imported;

    public AccountImportViewModel(UiAppContext context, Func<AcpSessionClient?> session, Func<Task> imported)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _imported = imported ?? throw new ArgumentNullException(nameof(imported));
    }

    /// <summary>Verified import: the backend confirms the Google identity in a browser before saving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeIndex), nameof(Description), nameof(NameLabel), nameof(SubmitText), nameof(BusyText), nameof(IsAuthUserInvalid), nameof(CanSubmit))]
    private bool _isVerify;

    /// <summary>The two modes, labeled in the current language.</summary>
    public IReadOnlyList<SegmentOption> Modes =>
        [new SegmentOption(Tr.ImportDirect, "arrow_upload"), new SegmentOption(Tr.ImportVerified, "shield")];

    public int ModeIndex
    {
        get => IsVerify ? 1 : 0;
        set => IsVerify = value == 1;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private string _cookieText = string.Empty;

    [ObservableProperty]
    private string _accountName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAuthUserInvalid), nameof(CanSubmit))]
    private string _authUser = string.Empty;

    [ObservableProperty]
    private string _email = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit), nameof(CanEdit), nameof(CanClose))]
    private bool _isImporting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    public bool HasError => Error.Length > 0;
    public bool CanEdit => !IsImporting;
    public bool CanClose => !IsImporting;

    public bool IsAuthUserInvalid =>
        IsVerify && AuthUser.Trim().Length > 0 && !AuthUserPattern().IsMatch(AuthUser.Trim());

    public bool CanSubmit => CookieText.Trim().Length > 0 && !IsImporting && !IsAuthUserInvalid;

    public string? SubmitText => IsVerify ? Tr.VerifyAndImport : Tr.Import;

    public string Description => IsVerify
        ? Tr.ImportVerifiedDescription
        : Tr.ImportDirectDescription;

    public string NameLabel => IsVerify ? Tr.NamePrefixOptional : Tr.NameOptional;
    public string BusyText => IsVerify ? Tr.VerifyingIdentity : Tr.Importing;

    /// <summary>Clears the form; a re-import starts verified with the account's index and email.</summary>
    public void Reset(bool verify = false, string authUser = "", string email = "")
    {
        IsVerify = verify;
        CookieText = string.Empty;
        AccountName = string.Empty;
        AuthUser = authUser;
        Email = email;
        Error = string.Empty;
    }

    public async Task<bool> SubmitAsync()
    {
        string raw = CookieText.Trim();
        if (raw.Length == 0 || IsImporting)
        {
            return false;
        }

        if (IsAuthUserInvalid)
        {
            Error = Tr.AuthUserInvalid;
            return false;
        }

        AcpSessionClient? session = _session();
        if (session is null)
        {
            Error = Tr.CurrentlyNotConnected;
            return false;
        }

        Error = string.Empty;
        IsImporting = true;
        try
        {
            string? name = string.IsNullOrWhiteSpace(AccountName) ? null : AccountName.Trim();
            JsonElement input = ParseCredentialInput(raw);
            if (IsVerify)
            {
                // The server takes Cookie input or a storage state, never both.
                bool storageState = input.ValueKind == JsonValueKind.Object &&
                    (input.TryGetProperty("origins", out _) || input.TryGetProperty("cookies", out _));
                string authUser = AuthUser.Trim();
                string email = Email.Trim();
                AccountProbeImportResponse result = await session.ProbeImportAccountAsync(new AccountProbeImportRequest
                {
                    StorageState = storageState ? input : null,
                    Cookies = storageState ? null : input,
                    AuthUser = authUser.Length > 0 ? authUser : null,
                    Email = email.Length > 0 ? email : null,
                    NamePrefix = name,
                }).ConfigureAwait(false);
                _context.Notifications.Notify(
                    NotificationSeverity.Success,
                    Tr.VerifiedAndImported(result.ImportedCount),
                    GatewayFormatters.DescribeProbeImport(result));
            }
            else
            {
                AccountImportResponse result = await session.ImportAccountAsync(new AccountImportRequest { Input = input, Name = name })
                    .ConfigureAwait(false);
                _context.Notifications.Notify(
                    NotificationSeverity.Success,
                    Tr.ImportedAccounts(result.Imported),
                    Tr.ProbeAfterImport);
            }

            IsImporting = false;
            await _imported().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ModuleViewModelBase.FormatException(ex);
            return false;
        }
        finally
        {
            IsImporting = false;
        }
    }

    [RelayCommand]
    public async Task ImportFromFileAsync()
    {
        try
        {
            string? content = await _context.Files.OpenTextFileAsync(Tr.ChooseCredentialsFile, ["json", "txt"])
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(content))
            {
                return;
            }

            if (content.Length > MaxFileLength)
            {
                Error = Tr.FileTooLarge;
                return;
            }

            CookieText = content;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ModuleViewModelBase.FormatException(ex);
        }
    }

    /// <summary>JSON text becomes the JSON value; anything else (Cookie header, Netscape text) a JSON string.</summary>
    internal static JsonElement ParseCredentialInput(string raw)
    {
        if (raw.StartsWith('[') || raw.StartsWith('{'))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(raw);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Not JSON after all: send it as Cookie text.
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(raw);
        }

        using JsonDocument text = JsonDocument.Parse(buffer.ToArray());
        return text.RootElement.Clone();
    }

    [GeneratedRegex(@"^\d{1,2}$")]
    private static partial Regex AuthUserPattern();
}
