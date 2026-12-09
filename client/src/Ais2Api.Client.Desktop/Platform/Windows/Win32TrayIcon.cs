// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ais2Api.Client.Desktop.Platform.Windows;

/// <summary>
/// Declarative menu item entry for <see cref="Win32TrayIcon"/> native Win32 popup menus.
/// </summary>
public sealed record Win32TrayMenuItem(
    uint Id,
    string Text,
    bool Enabled = true,
    bool IsDefault = false,
    bool IsSeparator = false,
    Action? OnClick = null);

/// <summary>
/// Standard notification icon severity for Windows <c>NOTIFYICONDATAW.dwInfoFlags</c>.
/// </summary>
public enum Win32BalloonIcon : uint
{
    None = 0x00000000,
    Info = 0x00000001,
    Warning = 0x00000002,
    Error = 0x00000003,
}

/// <summary>
/// NativeAOT-safe Win32 system tray icon (<c>Shell_NotifyIconW</c> with <c>NOTIFYICON_VERSION_4</c>,
/// <c>NIF_INFO</c> balloon/toast notifications without AUMID, <c>TaskbarCreated</c> recovery,
/// per-monitor DPI icon rebuilding, and native <c>HMENU</c> context menus).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class Win32TrayIcon : IDisposable
{
    private const string WindowClassName = "Ais2ApiClientTrayHost";
    private const uint TrayIconId = 1;
    private const uint WmNull = 0x0000;
    private const uint WmNcCreate = 0x0081;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmContextMenu = 0x007B;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmApp = 0x8000;
    private const uint TrayCallbackMessage = WmApp + 42;

    private const uint NinSelect = 0x0400;
    private const uint NinKeySelect = 0x0401;
    private const uint NinBalloonUserClick = 0x0405;

    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;

    private const int GwlpUserData = -21;
    private const int ErrorClassAlreadyExists = 1410;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private const uint DefaultDpi = 96;

    private const uint ImageIcon = 1;
    private const uint LrDefaultColor = 0x00000000;
    private const uint LrShared = 0x00008000;
    private const uint IconResourceVersion = 0x00030000;
    private const nint IdiApplication = 32512;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;
    private const uint NotifyIconVersion4 = 4;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NifShowTip = 0x00000080;

    private const uint NiifRespectQuietTime = 0x00000080;

    private const uint MfEnabled = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;

    private const uint TpmRightButton = 0x0002;
    private const uint TpmNoNotify = 0x0080;
    private const uint TpmReturnCmd = 0x0100;

    internal const int TipBufferLength = 128;
    internal const int InfoBufferLength = 256;
    internal const int InfoTitleBufferLength = 64;

    private readonly Action _onActivateWindow;
    private readonly Func<IReadOnlyList<Win32TrayMenuItem>>? _menuProvider;
    private readonly Func<int, byte[]?>? _iconPngProvider;
    private readonly Lock _stateLock = new();

    private IReadOnlyList<Win32TrayMenuItem> _menuItems = [];
    private byte[]? _currentIconPngBytes;
    private string _tooltip;
    private GCHandle _selfHandle;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private uint _taskbarCreatedMessage;
    private uint _currentDpi = DefaultDpi;
    private bool _iconAdded;
    private bool _menuOpen;
    private bool _disposed;

    public Win32TrayIcon(
        Action onActivateWindow,
        Func<IReadOnlyList<Win32TrayMenuItem>>? menuProvider = null,
        Func<int, byte[]?>? iconPngProvider = null,
        string initialTooltip = "ais2api",
        string windowTitle = "ais2api-tray")
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Win32TrayIcon is only supported on Windows.");
        }

        _onActivateWindow = onActivateWindow ?? throw new ArgumentNullException(nameof(onActivateWindow));
        _menuProvider = menuProvider;
        _iconPngProvider = iconPngProvider;
        _tooltip = initialTooltip ?? string.Empty;

        CreateHostWindowAndRegisterTray(string.IsNullOrWhiteSpace(windowTitle) ? "ais2api-tray" : windowTitle);
    }

    public bool IsCreated => _hwnd != IntPtr.Zero;
    public bool IsIconAdded => _iconAdded;
    public uint CurrentDpi => _currentDpi;
    public int CurrentIconSize => GetSmallIconWidthForDpi(_currentDpi);

    public void SetMenuItems(IReadOnlyList<Win32TrayMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_stateLock)
        {
            _menuItems = items;
        }
    }

    public bool UpdateTooltip(string tooltip)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return false;
            }

            _tooltip = tooltip ?? string.Empty;
        }

        return AddOrUpdateIcon(isAdd: false);
    }

    public bool UpdateIcon(ReadOnlySpan<byte> pngBytes)
    {
        byte[]? copy = pngBytes.IsEmpty ? null : pngBytes.ToArray();
        lock (_stateLock)
        {
            if (_disposed)
            {
                return false;
            }

            _currentIconPngBytes = copy;
        }

        ReloadIconForDpi(_currentDpi, copy);
        return AddOrUpdateIcon(isAdd: false);
    }

    public bool UpdateIconAndTooltip(ReadOnlySpan<byte> pngBytes, string tooltip)
    {
        byte[]? copy = pngBytes.IsEmpty ? null : pngBytes.ToArray();
        lock (_stateLock)
        {
            if (_disposed)
            {
                return false;
            }

            _currentIconPngBytes = copy;
            _tooltip = tooltip ?? string.Empty;
        }

        ReloadIconForDpi(_currentDpi, copy);
        return AddOrUpdateIcon(isAdd: false);
    }

    /// <summary>
    /// Displays a native Windows tray notification (<c>NIF_INFO</c>) without requiring an AUMID
    /// or Start Menu shortcut.
    /// </summary>
    public bool ShowNotification(
        string title,
        string message,
        Win32BalloonIcon icon = Win32BalloonIcon.Info)
    {
        IntPtr hwnd;
        lock (_stateLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero || !_iconAdded)
            {
                return false;
            }

            hwnd = _hwnd;
        }

        unsafe
        {
            NotifyIconDataW nid = default;
            nid.CbSize = (uint)sizeof(NotifyIconDataW);
            nid.HWnd = hwnd;
            nid.UId = TrayIconId;
            nid.UFlags = NifInfo | NifShowTip;
            nid.DwInfoFlags = (uint)icon | NiifRespectQuietTime;
            CopyUtf16Truncated(nid.SzInfoTitle, InfoTitleBufferLength, title);
            CopyUtf16Truncated(nid.SzInfo, InfoBufferLength, message);
            return Shell_NotifyIconW(NimModify, ref nid);
        }
    }

    /// <summary>
    /// Creates a uniquely owned Win32 <c>HICON</c> from raw PNG bytes via
    /// <c>CreateIconFromResourceEx</c>, falling back to the embedded application icon (<c>#32512</c>)
    /// or a copied <c>IDI_APPLICATION</c> icon when the PNG payload is empty or cannot be decoded.
    /// Callers must release the returned handle with <see cref="DestroyHIcon"/>.
    /// </summary>
    public static IntPtr CreateHIconFromPng(ReadOnlySpan<byte> pngBytes, int width, int height)
    {
        int desiredWidth = width > 0 ? width : 16;
        int desiredHeight = height > 0 ? height : 16;

        if (!pngBytes.IsEmpty)
        {
            unsafe
            {
                fixed (byte* pPng = pngBytes)
                {
                    IntPtr fromPng = CreateIconFromResourceEx(
                        pPng,
                        (uint)pngBytes.Length,
                        fIcon: true,
                        IconResourceVersion,
                        desiredWidth,
                        desiredHeight,
                        LrDefaultColor);
                    if (fromPng != IntPtr.Zero)
                    {
                        return fromPng;
                    }
                }
            }
        }

        IntPtr hInstance = GetModuleHandleW(null);
        IntPtr fromModule = LoadImageW(
            hInstance,
            IdiApplication,
            ImageIcon,
            desiredWidth,
            desiredHeight,
            LrDefaultColor);
        if (fromModule != IntPtr.Zero)
        {
            return fromModule;
        }

        IntPtr sharedDefault = LoadImageW(
            IntPtr.Zero,
            IdiApplication,
            ImageIcon,
            desiredWidth,
            desiredHeight,
            LrShared);
        return sharedDefault != IntPtr.Zero ? CopyIcon(sharedDefault) : IntPtr.Zero;
    }

    /// <summary>
    /// Releases an owned Win32 <c>HICON</c> handle created by <see cref="CreateHIconFromPng"/>.
    /// </summary>
    public static bool DestroyHIcon(IntPtr hIcon) => hIcon != IntPtr.Zero && DestroyIcon(hIcon);

    public void Dispose()
    {
        IntPtr hwnd;
        IntPtr hIcon;
        bool wasAdded;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            hwnd = _hwnd;
            hIcon = _hIcon;
            wasAdded = _iconAdded;
            _hwnd = IntPtr.Zero;
            _hIcon = IntPtr.Zero;
            _iconAdded = false;
        }

        if (wasAdded && hwnd != IntPtr.Zero)
        {
            unsafe
            {
                NotifyIconDataW nid = default;
                nid.CbSize = (uint)sizeof(NotifyIconDataW);
                nid.HWnd = hwnd;
                nid.UId = TrayIconId;
                _ = Shell_NotifyIconW(NimDelete, ref nid);
            }
        }

        if (hwnd != IntPtr.Zero)
        {
            SetWindowUserData(hwnd, IntPtr.Zero);
            _ = DestroyWindow(hwnd);
        }

        if (hIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(hIcon);
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }

    private void CreateHostWindowAndRegisterTray(string windowTitle)
    {
        IntPtr hInstance = GetModuleHandleW(null);
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        unsafe
        {
            fixed (char* pClassName = WindowClassName)
            {
                WndClassExW wc = default;
                wc.CbSize = (uint)sizeof(WndClassExW);
                wc.LpfnWndProc = &WndProc;
                wc.HInstance = hInstance;
                wc.LpszClassName = (ushort*)pClassName;

                ushort atom = RegisterClassExW(ref wc);
                if (atom == 0)
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err != ErrorClassAlreadyExists)
                    {
                        return;
                    }
                }
            }
        }

        _selfHandle = GCHandle.Alloc(this);
        IntPtr hwnd = CreateWindowExW(
            WsExToolWindow,
            WindowClassName,
            windowTitle,
            WsPopup,
            0,
            0,
            0,
            0,
            IntPtr.Zero, // Top-level hidden popup (NOT HWND_MESSAGE) so TaskbarCreated broadcasts arrive.
            IntPtr.Zero,
            hInstance,
            GCHandle.ToIntPtr(_selfHandle));

        if (hwnd == IntPtr.Zero)
        {
            _selfHandle.Free();
            return;
        }

        _hwnd = hwnd;
        uint dpi = GetDpiForWindow(hwnd);
        _currentDpi = dpi != 0 ? dpi : DefaultDpi;

        byte[]? initialPng = TryGetIconPngForDpi(_currentDpi);
        lock (_stateLock)
        {
            _currentIconPngBytes = initialPng;
        }

        ReloadIconForDpi(_currentDpi, initialPng);
        _ = AddOrUpdateIcon(isAdd: true);
    }

    private byte[]? TryGetIconPngForDpi(uint dpi)
    {
        if (_iconPngProvider is not null)
        {
            int size = GetSmallIconWidthForDpi(dpi);
            try
            {
                byte[]? provided = _iconPngProvider(size);
                if (provided is { Length: > 0 })
                {
                    return provided;
                }
            }
            catch
            {
                // Fall back to cached bytes or embedded icon resource.
            }
        }

        lock (_stateLock)
        {
            return _currentIconPngBytes;
        }
    }

    private void ReloadIconForDpi(uint dpi, byte[]? pngBytes)
    {
        uint effectiveDpi = dpi != 0 ? dpi : DefaultDpi;
        int cx = GetSmallIconWidthForDpi(effectiveDpi);
        int cy = GetSmallIconHeightForDpi(effectiveDpi);

        IntPtr newIcon = CreateHIconFromPng(pngBytes is null ? ReadOnlySpan<byte>.Empty : pngBytes, cx, cy);
        IntPtr oldIcon;

        lock (_stateLock)
        {
            if (_disposed)
            {
                oldIcon = newIcon;
                newIcon = IntPtr.Zero;
            }
            else
            {
                oldIcon = _hIcon;
                _hIcon = newIcon;
            }
        }

        if (oldIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(oldIcon);
        }
    }

    private bool AddOrUpdateIcon(bool isAdd)
    {
        IntPtr hwnd;
        IntPtr hIcon;
        string tooltip;
        bool alreadyAdded;

        lock (_stateLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return false;
            }

            hwnd = _hwnd;
            hIcon = _hIcon;
            tooltip = _tooltip;
            alreadyAdded = _iconAdded;
        }

        unsafe
        {
            NotifyIconDataW nid = default;
            nid.CbSize = (uint)sizeof(NotifyIconDataW);
            nid.HWnd = hwnd;
            nid.UId = TrayIconId;
            nid.UFlags = NifMessage | NifIcon | NifTip | NifShowTip;
            nid.UCallbackMessage = TrayCallbackMessage;
            nid.HIcon = hIcon;
            nid.UTimeoutOrVersion = NotifyIconVersion4;
            CopyUtf16Truncated(nid.SzTip, TipBufferLength, tooltip);

            if (isAdd || !alreadyAdded)
            {
                if (!Shell_NotifyIconW(NimAdd, ref nid))
                {
                    return false;
                }

                lock (_stateLock)
                {
                    _iconAdded = true;
                }

                _ = Shell_NotifyIconW(NimSetVersion, ref nid);
                return true;
            }

            return Shell_NotifyIconW(NimModify, ref nid);
        }
    }

    private void ShowContextMenu(IntPtr hwnd, Point anchor)
    {
        if (_menuOpen || _disposed)
        {
            return;
        }

        IReadOnlyList<Win32TrayMenuItem> items;
        if (_menuProvider is not null)
        {
            items = _menuProvider();
        }
        else
        {
            lock (_stateLock)
            {
                items = _menuItems;
            }
        }

        if (items.Count == 0)
        {
            return;
        }

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        Dictionary<uint, Action> actions = new(items.Count);
        uint defaultItemId = 0;

        _menuOpen = true;
        uint selectedCommand = 0;
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                Win32TrayMenuItem item = items[i];
                if (item.IsSeparator)
                {
                    _ = AppendMenuW(menu, MfSeparator, 0, null);
                    continue;
                }

                uint flags = MfString | (item.Enabled ? MfEnabled : MfGrayed);
                _ = AppendMenuW(menu, flags, item.Id, item.Text);
                if (item.IsDefault && defaultItemId == 0)
                {
                    _ = SetMenuDefaultItem(menu, item.Id, 0);
                    defaultItemId = item.Id;
                }

                if (item.OnClick is not null)
                {
                    actions[item.Id] = item.OnClick;
                }
            }

            _ = SetForegroundWindow(hwnd);
            selectedCommand = TrackPopupMenuEx(
                menu,
                TpmReturnCmd | TpmRightButton | TpmNoNotify,
                anchor.X,
                anchor.Y,
                hwnd,
                IntPtr.Zero);
            _ = PostMessageW(hwnd, WmNull, 0, 0);
        }
        finally
        {
            _ = DestroyMenu(menu);
            _menuOpen = false;
        }

        if (selectedCommand != 0 && actions.TryGetValue(selectedCommand, out Action? handler))
        {
            handler();
        }
    }

    private nint HandleMessage(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            lock (_stateLock)
            {
                _iconAdded = false;
            }

            _ = AddOrUpdateIcon(isAdd: true);
            return 0;
        }

        switch (msg)
        {
            case WmDpiChanged:
            {
                uint dpi = (uint)((wParam >> 16) & 0xFFFF);
                _currentDpi = dpi != 0 ? dpi : DefaultDpi;
                byte[]? pngBytes = TryGetIconPngForDpi(_currentDpi);
                ReloadIconForDpi(_currentDpi, pngBytes);
                _ = AddOrUpdateIcon(isAdd: false);
                return 0;
            }

            case TrayCallbackMessage:
            {
                uint trayEvent = unchecked((uint)(lParam & 0xFFFF));
                if (trayEvent is WmLButtonUp or NinSelect or NinKeySelect or NinBalloonUserClick)
                {
                    _onActivateWindow();
                }
                // Under NOTIFYICON_VERSION_4, Explorer sends WM_CONTEXTMENU after right-click (and on Shift+F10).
                // Handling WM_RBUTTONUP as well would open the menu twice.
                else if (trayEvent == WmContextMenu)
                {
                    Point pt;
                    if (!GetCursorPos(out pt))
                    {
                        pt = new Point
                        {
                            X = unchecked((short)(wParam & 0xFFFF)),
                            Y = unchecked((short)((wParam >> 16) & 0xFFFF)),
                        };
                    }

                    ShowContextMenu(hwnd, pt);
                }

                return 0;
            }

            case WmNcDestroy:
            {
                SetWindowUserData(hwnd, IntPtr.Zero);
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }

            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            IntPtr handlePtr;
            if (msg == WmNcCreate)
            {
                unsafe
                {
                    CreateStructW* cs = (CreateStructW*)lParam;
                    handlePtr = cs is not null ? cs->LpCreateParams : IntPtr.Zero;
                }

                SetWindowUserData(hwnd, handlePtr);
            }
            else
            {
                handlePtr = GetWindowUserData(hwnd);
            }

            if (handlePtr != IntPtr.Zero)
            {
                GCHandle handle = GCHandle.FromIntPtr(handlePtr);
                if (handle.IsAllocated && handle.Target is Win32TrayIcon self)
                {
                    return self.HandleMessage(hwnd, msg, wParam, lParam);
                }
            }
        }
        catch
        {
            // Never let managed exceptions cross an [UnmanagedCallersOnly] boundary.
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    internal static int GetNotifyIconDataWSize()
    {
        unsafe
        {
            return sizeof(NotifyIconDataW);
        }
    }

    internal static NotifyIconDataWOffsets GetNotifyIconDataWOffsets()
    {
        unsafe
        {
            NotifyIconDataW sample = default;
            byte* origin = (byte*)&sample;
            return new NotifyIconDataWOffsets(
                CbSize: (int)((byte*)&sample.CbSize - origin),
                HWnd: (int)((byte*)&sample.HWnd - origin),
                UId: (int)((byte*)&sample.UId - origin),
                UFlags: (int)((byte*)&sample.UFlags - origin),
                UCallbackMessage: (int)((byte*)&sample.UCallbackMessage - origin),
                HIcon: (int)((byte*)&sample.HIcon - origin),
                SzTip: (int)((byte*)sample.SzTip - origin),
                DwState: (int)((byte*)&sample.DwState - origin),
                DwStateMask: (int)((byte*)&sample.DwStateMask - origin),
                SzInfo: (int)((byte*)sample.SzInfo - origin),
                UTimeoutOrVersion: (int)((byte*)&sample.UTimeoutOrVersion - origin),
                SzInfoTitle: (int)((byte*)sample.SzInfoTitle - origin),
                DwInfoFlags: (int)((byte*)&sample.DwInfoFlags - origin),
                GuidItem: (int)((byte*)&sample.GuidItem - origin),
                HBalloonIcon: (int)((byte*)&sample.HBalloonIcon - origin));
        }
    }

    internal static string CopyToBufferAndReadBack(
        int bufferLength,
        string? text,
        out int writtenLength,
        out bool nulTerminated)
    {
        ushort[] buffer = new ushort[bufferLength];
        // Pre-fill with sentinel so NUL termination is genuinely verified.
        Array.Fill(buffer, (ushort)0xFFFF);
        unsafe
        {
            fixed (ushort* pBuf = buffer)
            {
                writtenLength = CopyUtf16Truncated(pBuf, bufferLength, text);
            }
        }

        nulTerminated = bufferLength > 0 && writtenLength < bufferLength && buffer[writtenLength] == 0;
        char[] chars = new char[writtenLength];
        for (int i = 0; i < writtenLength; i++)
        {
            chars[i] = (char)buffer[i];
        }

        return new string(chars);
    }

    internal readonly record struct NotifyIconDataWOffsets(
        int CbSize,
        int HWnd,
        int UId,
        int UFlags,
        int UCallbackMessage,
        int HIcon,
        int SzTip,
        int DwState,
        int DwStateMask,
        int SzInfo,
        int UTimeoutOrVersion,
        int SzInfoTitle,
        int DwInfoFlags,
        int GuidItem,
        int HBalloonIcon);

    internal static unsafe int CopyUtf16Truncated(ushort* destination, int bufferLength, string? text)
    {
        if (destination is null || bufferLength <= 0)
        {
            return 0;
        }

        string truncated = TruncateUtf16(text, bufferLength - 1);
        for (int i = 0; i < truncated.Length; i++)
        {
            destination[i] = truncated[i];
        }

        destination[truncated.Length] = 0;
        return truncated.Length;
    }

    internal static string TruncateUtf16(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value) || maxChars <= 0)
        {
            return string.Empty;
        }

        if (value.Length <= maxChars)
        {
            return value;
        }

        if (maxChars == 1)
        {
            return char.IsSurrogate(value[0]) ? string.Empty : value[..1];
        }

        int cut = maxChars - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return string.Concat(value.AsSpan(0, cut), "\u2026");
    }

    private static int GetSmallIconWidthForDpi(uint dpi)
    {
        int size = GetSystemMetricsForDpi(SmCxSmIcon, dpi != 0 ? dpi : DefaultDpi);
        return size > 0 ? size : 16;
    }

    private static int GetSmallIconHeightForDpi(uint dpi)
    {
        int size = GetSystemMetricsForDpi(SmCySmIcon, dpi != 0 ? dpi : DefaultDpi);
        return size > 0 ? size : 16;
    }

    private static IntPtr GetWindowUserData(IntPtr hwnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtrW(hwnd, GwlpUserData) : GetWindowLongW(hwnd, GwlpUserData);

    private static void SetWindowUserData(IntPtr hwnd, IntPtr value)
    {
        if (IntPtr.Size == 8)
        {
            _ = SetWindowLongPtrW(hwnd, GwlpUserData, value);
        }
        else
        {
            _ = SetWindowLongW(hwnd, GwlpUserData, value);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct NotifyIconDataW
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public IntPtr HIcon;
        public fixed ushort SzTip[TipBufferLength];
        public uint DwState;
        public uint DwStateMask;
        public fixed ushort SzInfo[InfoBufferLength];
        public uint UTimeoutOrVersion;
        public fixed ushort SzInfoTitle[InfoTitleBufferLength];
        public uint DwInfoFlags;
        public Guid GuidItem;
        public IntPtr HBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WndClassExW
    {
        public uint CbSize;
        public uint Style;
        public delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, nint, nint> LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public IntPtr HInstance;
        public IntPtr HIcon;
        public IntPtr HCursor;
        public IntPtr HbrBackground;
        public ushort* LpszMenuName;
        public ushort* LpszClassName;
        public IntPtr HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct CreateStructW
    {
        public IntPtr LpCreateParams;
        public IntPtr HInstance;
        public IntPtr HMenu;
        public IntPtr HWndParent;
        public int Cy;
        public int Cx;
        public int Y;
        public int X;
        public int Style;
        public ushort* LpszName;
        public ushort* LpszClass;
        public uint DwExStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr GetModuleHandleW(string? lpModuleName);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string lpString);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(ref WndClassExW lpwcx);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(IntPtr hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr GetWindowLongW(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetWindowLongW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial IntPtr CreateIconFromResourceEx(
        byte* presbits,
        uint dwResSize,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr LoadImageW(
        IntPtr hInst,
        IntPtr name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr CopyIcon(IntPtr hIcon);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);

    [LibraryImport("shell32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr CreatePopupMenu();

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(IntPtr hMenu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint TrackPopupMenuEx(
        IntPtr hMenu,
        uint uFlags,
        int x,
        int y,
        IntPtr hwnd,
        IntPtr lptpm);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(IntPtr hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point lpPoint);
}
