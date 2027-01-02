// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;
using System.Globalization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The accounts page: the list, account details, backup and sync, and the import dialog.</summary>
public static partial class Tr
{
    public static string AccountsTitle => T("账号", "Accounts");

    // List and toolbar
    public static string ImportAccounts => T("导入账号", "Import accounts");
    public static string ProbeAll => T("探测全部", "Probe all");
    public static string UseAutoBackendForAll => T("全部账号使用自动后端", "Use the automatic backend for all accounts");
    public static string UseCamoufoxForAll => T("全部账号使用 Camoufox", "Use Camoufox for all accounts");
    public static string UseSpiderMonkeyForAll => T("全部账号使用 SpiderMonkey", "Use SpiderMonkey for all accounts");
    public static string Probing => T("正在探测", "Probing");
    public static string ProbingDetail => T("后端正在通过浏览器逐个确认账号身份，可能需要数分钟。", "The backend is confirming each account in a browser. This can take a few minutes.");
    public static string QuotaUpdateFailed => T("额度数据更新失败，继续使用已保存的数据", "Couldn't update the quota data; using the saved data");
    public static string DailyQuota => T("每日额度", "Daily quota");
    public static string QuotaData => T("额度数据", "Quota data");
    public static string CheckForUpdates => T("检查更新", "Check for updates");
    public static string Rules => T("规则", "Rules");
    public static string QuotaRules => T("AI Studio Playground 的每日额度按订阅等级区分，在太平洋时间零点重置（北京时间冬令时 16:00、夏令时 15:00），次数或 Token 任一项用完即当日不可用；Plus 账号的额度与 Free 相同。额度表是社区观测值，从项目仓库自动更新，可能随 Google 调整而变化。换号时跳过订阅等级无法使用该模型的账号，并优先使用低等级账号；今日用量只统计经本服务发出的请求，估算用完的账号排到最后但不会被拒绝。", "AI Studio Playground's daily quotas depend on the plan and reset at midnight Pacific time (16:00 Beijing time in winter, 15:00 in summer). Once either the requests or the tokens run out, the account can't be used that day; Plus accounts get the same quota as Free. The quota table holds community observations, updates itself from the project repository and may change as Google adjusts it. When switching accounts, ais2api skips accounts whose plan can't use the model and prefers lower plans. Today's usage counts only requests sent through this service; accounts estimated to be used up go last but aren't refused.");
    public static string SearchAccountsPlaceholder => T("搜索名称、邮箱或 ID", "Search name, email or ID");
    public static string SearchAccounts => T("搜索账号", "Search accounts");
    public static string Filter => T("筛选", "Filter");
    public static string NoAccountsTitle => T("还没有账号", "No accounts yet");
    public static string NoAccountsMessage => T("导入 AI Studio 的 Cookie 或 storage state 后，网关才能代理生成请求。", "Import AI Studio cookies or a storage state so the gateway can serve generation requests.");
    public static string NoMatchingAccounts => T("没有匹配的账号", "No matching accounts");
    public static string AccountList => T("账号列表", "Account list");
    public static string Backup => T("备份", "Backup");
    public static string EncryptedBackup => T("加密备份与同步", "Encrypted backup and sync");
    public static string EncryptedBackupHint => T("导出或导入 .ais2vault，或把账号同步到其他网关", "Export or import .ais2vault, or sync accounts to another gateway");
    public static string FilterAll => T("全部", "All");
    public static string FilterAvailable => T("可用", "Available");
    public static string FilterUnavailable => T("不可用", "Unavailable");

    // Row menu and details
    public static string SetAsPreferred => T("设为首选", "Set as preferred");
    public static string ProbeSignIn => T("探测登录状态", "Probe sign-in");
    public static string ReimportCookiesMenu => T("重新导入 Cookie…", "Re-import cookies…");
    public static string ReimportCookies => T("重新导入 Cookie", "Re-import cookies");
    public static string ClearAllCooldowns => T("清除全部冷却", "Clear all cooldowns");
    public static string ResetFailures => T("重置失败与禁用状态", "Reset failures and disabled state");
    public static string DeleteAccount => T("删除账号", "Delete account");
    public static string Preferred => T("首选", "Preferred");
    public static string AccountInfo => T("账号信息", "Account info");
    public static string AccountInfoHint => T("ID、邮箱、订阅等级与浏览器指纹", "ID, email, plan and browser fingerprint");
    public static string Email => T("邮箱", "Email");
    public static string AccountIndex => T("账号索引", "Account index");
    public static string Plan => T("订阅等级", "Plan");
    public static string BrowserBackend => T("浏览器后端", "Browser backend");
    public static string ProxyExit => T("代理出口", "Proxy exit");
    public static string ProxyRoutingSection => T("代理路由", "Proxy routing");
    public static string AccountProxyExitHeader => T("账号代理出口", "Account proxy exit");
    public static string ProxyChoiceAuto => T("自动（代理池粘性分配）", "Auto (pool sticky)");
    public static string ProxyChoiceAutoHint => T("取消固定，由代理池自动粘性分配健康节点。", "Unpin and let the proxy pool assign a sticky healthy node automatically.");
    public static string ProxyChoiceGlobal => T("全局代理", "Global proxy");
    public static string ProxyChoiceGlobalHint => T("始终使用配置中的全局上游代理（proxy）。", "Always use the global upstream proxy setting (proxy).");
    public static string ProxyChoiceDirect => T("直连（不使用代理）", "Direct (no proxy)");
    public static string ProxyChoiceDirectHint => T("绕过代理池与全局代理，直接连接上游。", "Bypass the proxy pool and global proxy and connect directly.");
    public static string ProxyChoiceMissing(string id) => T($"{id}（节点已移除）", $"{id} (missing)");
    public static string ProxyChoiceMissingHint => T("当前绑定的代理节点已从配置中移除；请选择新的出口或切换为自动分配。", "The bound proxy node was removed from configuration; select a new exit or switch to Auto.");
    public static string ProxyChoiceUnknown(string id) => T($"{id}（节点状态未知）", $"{id} (status unknown)");
    public static string ProxyChoiceUnknownHint => T("暂未获取到代理池节点状态；保留当前绑定，或选择其他出口。", "Proxy pool node status is unavailable; keeping the current binding or select another exit.");
    public static string ProxyNodeDisabledSuffix => T("（已禁用）", " (disabled)");
    public static string AccountProxySaved => T("账号代理出口已更新", "Account proxy exit updated");
    public static string AccountProxyAutoCurrent(string effective, string status) =>
        T($"自动粘性分配；当前生效：{effective}（{status}）。", $"Auto sticky; currently using {effective} ({status}).");
    public static string AccountUnsupported => T("该 Google 账号不受 AI Studio 支持", "This Google account isn't supported by AI Studio");
    public static string FingerprintSeed => T("指纹种子", "Fingerprint seed");
    public static string TodaysQuota => T("今日额度", "Today's quota");
    public static string UsedUp => T("已用完", "Used up");
    public static string UsageNote => T("用量只统计经本服务发出的请求（续写的每一轮各算一次），在其他地方使用同一账号不会计入。“重置失败与禁用状态”会清空今日用量。", "Usage counts only requests sent through this service (each continuation round counts once); using the same account elsewhere isn't counted. “Reset failures and disabled state” clears today's usage.");
    public static string Cooldowns => T("冷却", "Cooldowns");
    public static string CooldownsHint => T("清除冷却会同时清除额度计数，但不清除今日用量", "Clearing cooldowns also clears the quota counters, but not today's usage");
    public static string ClearAllShort => T("清除全部", "Clear all");
    public static string ClearManually => T("需手动清除", "Clear manually");
    public static string CooldownNote => T("额度类限制（每分钟、每日、按模型）会持久记录：同一太平洋时间日内重复触发时冷却逐级延长，按上游重试提示最长可达一天，凭据刷新后仍然保留；每日额度 429 且今日用量估算也已用完时，直接冷却到额度重置。权限类失败不会自动解除。“需同意条款”表示 AI Studio 要求账号同意条款，ais2api 只会自动继续欢迎对话框：请用此账号在普通浏览器中登录 AI Studio 并同意，再清除冷却。", "Quota limits (per minute, per day, per model) are kept: repeated hits within the same Pacific day lengthen the cooldown step by step, up to a day following the upstream retry hint, and they survive a credential refresh. A daily-quota 429 while today's estimated usage is also used up cools the account down until the quota resets. Permission failures don't clear by themselves. “Terms acceptance required” means AI Studio wants the account to accept its terms, and ais2api only continues the welcome dialog by itself: sign in to AI Studio with this account in a normal browser, accept the terms, then clear the cooldown.");
    public static string FingerprintAndBackend => T("浏览器指纹与后端", "Browser fingerprint and backend");
    public static string FingerprintNote => T("每个账号拥有固定的 Firefox 浏览器指纹，让 Google 始终看到同一台设备；时区和语言默认跟随本机地区设置。修改在下次使用该账号时生效。", "Each account has a fixed Firefox browser fingerprint, so Google always sees the same device. The time zone and language follow the host's regional settings by default. Changes take effect the next time the account is used.");
    public static string TimeZone => T("时区", "Time zone");
    public static string TimeZoneHint => T("留空则跟随本机；建议与代理出口所在地区一致。", "Leave empty to follow the host. Ideally match the region of the proxy exit.");
    public static string Language => T("语言", "Language");
    public static string LanguageHint => T("留空则跟随本机；同时决定页面语言与 Accept-Language 请求头。", "Leave empty to follow the host. Also sets the page language and the Accept-Language header.");
    public static string DeviceFingerprint => T("设备指纹", "Device fingerprint");
    public static string RegenerateFingerprintTip => T("换成全新的设备特征。仅在账号疑似因设备特征受限时使用。", "Switch to an entirely new device profile. Use it only when the account seems restricted because of its device.");
    public static string Regenerate => T("重新生成", "Regenerate");
    public static string Identity => T("身份", "Identity");
    public static string InEffect => T("当前生效", "In effect");
    public static string Maintenance => T("维护", "Maintenance");
    public static string ReimportCookiesHint => T("验证身份后更新同一账号的凭据", "Verify the identity, then update this account's credentials");
    public static string AlsoClearsTodaysUsage => T("同时清空今日用量", "Also clears today's usage");
    public static string DeleteAccountHint => T("从数据库中永久删除此账号及其凭据，无法撤销", "Permanently delete this account and its credentials from the database. This can't be undone.");

    // Backup and sync
    public static string TransferNote => T("把账号凭据、浏览器指纹种子与身份加密打包为 .ais2vault，可导入到其他 ais2api；也可以直接同步到工作区中另一个已连接的网关。", "Pack account credentials, browser fingerprint seeds and identities into an encrypted .ais2vault that another ais2api can import, or sync them straight to another connected gateway in the workspace.");
    public static string AccountsToProcess => T("要处理的账号", "Accounts to process");
    public static string EncryptedFile => T("加密文件", "Encrypted file");
    public static string Passphrase => T("加密口令", "Passphrase");
    public static string PassphraseHint => T("至少 8 个字节；留空则在操作时询问", "At least 8 bytes; leave empty to be asked each time");
    public static string IncludeModelLists => T("同时包含各账号的模型列表", "Include each account's model list");
    public static string ExportVault => T("导出 .ais2vault", "Export .ais2vault");
    public static string ExportVaultHint => T("保存为加密文件", "Save as an encrypted file");
    public static string ImportVault => T("导入 .ais2vault", "Import .ais2vault");
    public static string ImportVaultHint => T("从加密文件导入账号", "Import accounts from an encrypted file");
    public static string SyncToOtherGateway => T("同步到其他网关", "Sync to another gateway");
    public static string TargetGateway => T("目标网关", "Target gateway");
    public static string TargetGatewayHint => T("在内存中加密后直接导入目标网关，凭据不落盘。", "Encrypted in memory and imported straight into the target gateway; credentials never touch the disk.");
    public static string NoOtherGateways => T("工作区中没有其他已连接的网关", "No other connected gateway in the workspace");
    public static string Sync => T("同步", "Sync");

    // Row texts
    public static string QuotaAvailable => T("可用", "Available");
    public static string NoKnownLimit => T("无已知上限", "No known limit");
    public static string NotUsedThroughServiceToday => T("今日尚未经本服务使用", "Not used through this service today");
    public static string GlobalAllModels => T("全局（所有模型）", "Global (all models)");
    public static string Ended => T("已结束", "Ended");
    public static string PermissionFailuresStay => T("权限类失败不会自动解除", "Permission failures don't clear by themselves");
    public static string EnableAccount => T("启用账号", "Enable account");
    public static string DisableAccount => T("禁用账号", "Disable account");
    public static string FollowHost => T("跟随本机", "Follow host");
    public static string EnterIanaTimeZone => T("请输入 IANA 时区名，例如 Asia/Shanghai", "Enter an IANA time zone, such as Asia/Shanghai");
    public static string EnterLanguageTag => T("请输入语言标签，例如 zh-CN、en-US", "Enter a language tag, such as zh-CN or en-US");

    // Messages
    public static string AccountIdCopied => T("已复制账号 ID", "Account ID copied");
    public static string AllAccountsConfirmed => T("全部账号身份已确认", "All accounts confirmed");
    public static string ProbeFailed => T("探测失败", "Probe failed");
    public static string PreferredAccountSwitched => T("已切换首选账号", "Preferred account switched");
    public static string Switch => T("切换", "Switch");
    public static string TakesEffectNextUseEach => T("下次使用各账号时生效。", "Takes effect the next time each account is used.");
    public static string AccountEnabled => T("账号已启用", "Account enabled");
    public static string AccountDisabled => T("账号已禁用", "Account disabled");
    public static string FailuresReset => T("已重置失败与禁用状态", "Failures and disabled state reset");
    public static string AllCooldownsCleared => T("已清除全部冷却", "All cooldowns cleared");
    public static string GlobalScope => T("全局", "global");
    public static string SelectAccountFirst => T("请先选择账号。", "Select an account first.");
    public static string IdentityConfirmed => T("身份已确认", "Identity confirmed");
    public static string IdentityNotConfirmed => T("未能确认身份", "Couldn't confirm the identity");
    public static string NoResultReturned => T("没有返回结果", "No result returned");
    public static string RenameAccount => T("重命名账号", "Rename account");
    public static string RenameAccountHint => T("留空则显示邮箱或 ID。", "Leave empty to show the email or ID.");
    public static string AccountNamePlaceholder => T("名称", "Name");
    public static string NameUpdated => T("名称已更新", "Name updated");
    public static string AccountDeleted => T("账号已删除", "Account deleted");
    public static string FingerprintAndBackendSaved => T("浏览器指纹与后端已保存", "Browser fingerprint and backend saved");
    public static string RegionSaved => T("浏览器时区与语言已保存", "Browser time zone and language saved");
    public static string TakesEffectNextUse => T("下次使用该账号时生效。", "Takes effect the next time the account is used.");
    public static string RegenerateFingerprintTitle => T("重新生成指纹？", "Regenerate the fingerprint?");
    public static string RegenerateFingerprintMessage => T("Google 会把该账号视为在一台新设备上登录，可能触发额外的安全验证。此操作无法撤销。", "Google will see the account sign in on a new device, which may trigger extra security checks. This can't be undone.");
    public static string ConfirmRegenerate => T("确认重新生成", "Regenerate");
    public static string FingerprintRegenerated => T("已生成新的浏览器指纹", "New browser fingerprint generated");
    public static string FingerprintRegeneratedDetail => T("下次使用该账号时浏览器会以新指纹重启。", "The browser restarts with the new fingerprint the next time the account is used.");
    public static string ExportVaultTitle => T("导出加密 .ais2vault", "Export encrypted .ais2vault");
    public static string ExportVaultMessage => T("请输入至少 8 个字节的加密口令，导入时需要同一口令。", "Enter a passphrase of at least 8 bytes. Importing needs the same passphrase.");
    public static string AtLeast8Bytes => T("至少 8 个字节", "At least 8 bytes");
    public static string PassphraseTooShort => T("加密口令长度至少需要 8 个字节。", "The passphrase must be at least 8 bytes.");
    public static string SaveVaultTitle => T("保存 .ais2vault 加密账号包", "Save the encrypted .ais2vault account package");
    public static string VaultExported => T("已导出 .ais2vault", "Exported .ais2vault");
    public static string ChooseVaultFile => T("选择 .ais2vault 文件", "Choose an .ais2vault file");
    public static string ImportVaultTitle => T("导入加密 .ais2vault", "Import encrypted .ais2vault");
    public static string ImportVaultMessage => T("请输入该加密账号包的口令。", "Enter the passphrase of this package.");
    public static string PassphrasePlaceholder => T("口令", "Passphrase");
    public static string VaultImported => T("已导入 .ais2vault", "Imported .ais2vault");
    public static string ConnectAnotherGatewayFirst => T("请先在工作区连接另一个网关。", "Connect another gateway in the workspace first.");
    public static string AccountsSynced => T("账号同步完成", "Accounts synced");
    public static string OperationTimedOut => T("等待后台任务超时。", "Timed out waiting for the background operation.");
    public static string OperationFailed => T("后台任务失败。", "The background operation failed.");
    public static string SignInNeeded => T("需要重新登录（Cookie 已失效）", "Sign-in needed (the cookies expired)");
    public static string RegionBlocked => T("当前地区无法使用 AI Studio", "AI Studio isn't available in this region");
    public static string IdentityAmbiguous => T("页面上存在多个账号，无法确定身份", "Several accounts are signed in on the page, so the identity is unclear");
    public static string IdentityUnconfirmed => T("身份未确认（页面尚未加载出邮箱）", "Identity not confirmed (the page didn't show the email yet)");

    // Import dialog
    public static string ImportMode => T("导入方式", "Import mode");
    public static string Credentials => T("凭据内容", "Credentials");
    public static string ReadFromFile => T("从文件读取", "Read from file");
    public static string CredentialsPlaceholder => T("SID=…; __Secure-1PSID=…   或粘贴 JSON", "SID=…; __Secure-1PSID=…   or paste JSON");
    public static string AccountIndexOptional => T("账号索引 authuser（可选）", "Account index authuser (optional)");
    public static string EnterOneOrTwoDigits => T("请输入一到两位数字。", "Enter one or two digits.");
    public static string ExpectedEmailOptional => T("预期邮箱（可选）", "Expected email (optional)");
    public static string ExpectedEmail => T("预期邮箱", "Expected email");
    public static string ImportDirect => T("直接导入", "Import directly");
    public static string ImportVerified => T("验证后导入", "Verify, then import");
    public static string VerifyAndImport => T("验证并导入", "Verify and import");
    public static string ImportVerifiedDescription => T("后端会启动浏览器确认 Google 账号身份后再保存；重复导入会更新同一账号。未指定账号索引时依次探测 0–7，单个索引未登录会继续，连续三次失败后停止，最长可能需要数分钟。storage state 中的 localStorage 会被丢弃，仅保留 Cookie。", "The backend opens a browser to confirm the Google identity before saving; importing the same account again updates it. Without an account index it tries 0–7 in turn, moves on when an index isn't signed in and stops after three failures in a row, which can take a few minutes. The localStorage of a storage state is discarded; only the cookies are kept.");
    public static string ImportDirectDescription => T("支持 Cookie 请求头、Netscape Cookie 文本、Cookie JSON、storage state 和凭据包。凭据只保存在后端数据库，不会返回到客户端。", "Accepts a Cookie header, Netscape cookie text, cookie JSON, a storage state or a credentials package. Credentials are stored only in the backend database and never sent back to the client.");
    public static string NamePrefixOptional => T("名称前缀（可选）", "Name prefix (optional)");
    public static string NameOptional => T("名称（可选）", "Name (optional)");
    public static string VerifyingIdentity => T("正在启动浏览器验证身份，请稍候…", "Opening a browser to verify the identity…");
    public static string Importing => T("正在导入…", "Importing…");
    public static string AuthUserInvalid => T("账号索引 authuser 应为一到两位数字。", "The account index authuser must be one or two digits.");
    public static string ProbeAfterImport => T("建议随后执行一次账号探测以确认登录状态。", "Probe the accounts afterwards to confirm they're signed in.");
    public static string ChooseCredentialsFile => T("选择凭据文件", "Choose a credentials file");
    public static string FileTooLarge => T("文件超过 1 MiB。", "The file is larger than 1 MiB.");

    public static string RequestsAndTokens(string requests, string tokens) =>
        T($"次数 {requests} · Token {tokens}", $"Requests {requests} · tokens {tokens}");

    public static string ReasonAndCount(string reason, int count) =>
        T($"{reason} · {count.ToString(CultureInfo.InvariantCulture)} 次", $"{reason} · {Locale.Plural(count, "time")}");

    public static string UntilTime(string text, string timestamp) =>
        T($"{text}，至 {timestamp}", $"{text}, until {timestamp}");

    public static string FingerprintSummary(string seed, string timezone, string locale) =>
        T($"浏览器指纹种子 {seed}；时区 {timezone}；语言 {locale}",
          $"Browser fingerprint seed {seed}; time zone {timezone}; language {locale}");

    public static string QuotaUsedUpFor(IEnumerable<string> models) =>
        Locale.IsEnglish ? $"Daily quota used up: {string.Join(", ", models)}" : $"今日额度已用完：{string.Join("、", models)}";

    public static string ModelsUsedUp(int count) =>
        T($"{count.ToString(CultureInfo.InvariantCulture)} 个模型额度用完", $"{Locale.Plural(count, "model")} used up");

    /// <summary>A text box watermark: follows the host, with the host's value when known.</summary>
    public static string FollowHostValue(string? hostValue) =>
        string.IsNullOrEmpty(hostValue) ? FollowHost : T($"跟随本机（{hostValue}）", $"Follow host ({hostValue})");

    public static string SyncAllAccounts(int count) =>
        T($"将处理全部 {count.ToString(CultureInfo.InvariantCulture)} 个账号；勾选账号可只处理所选账号。",
          $"All {Locale.Plural(count, "account")} will be processed. Check accounts to process only those.");

    public static string SyncSelectedAccounts(int count) =>
        T($"已选择 {count.ToString(CultureInfo.InvariantCulture)} 个账号。", $"{Locale.Plural(count, "account")} selected.");

    public static string QuotaResetsAtPacificMidnight(string countdown, double dayHours) =>
        T($"太平洋时间零点重置，还有 {countdown}（当日 {dayHours.ToString("0", CultureInfo.InvariantCulture)} 小时）",
          $"Resets at midnight Pacific time, in {countdown} (today has {dayHours.ToString("0", CultureInfo.InvariantCulture)} hours)");

    public static string ProbeFinishedWithFailures(int failed) =>
        T($"探测完成，{failed.ToString(CultureInfo.InvariantCulture)} 个账号未通过", $"Probe finished: {Locale.Plural(failed, "account")} failed");

    public static string UseBackendForAllTitle(string backend) =>
        T($"全部账号使用 {backend}", $"Use {backend} for all accounts");

    public static string UseBackendForAllMessage(string backend) =>
        T($"将所有账号的浏览器后端设为“{backend}”，下次使用各账号时生效。",
          $"Set the browser backend of every account to {backend}. It takes effect the next time each account is used.");

    public static string AllAccountsSwitchedTo(string backend) =>
        T($"已将全部账号切换为 {backend}", $"All accounts now use {backend}");

    public static string PreferredAccountSet(string name) =>
        T($"已将「{name}」设为首选账号", $"{name} is now the preferred account");

    public static string CooldownCleared(string scope) =>
        T($"已清除 {scope} 冷却", $"Cleared the {scope} cooldown");

    public static string DeleteAccountMessage(string name) =>
        T($"将从数据库中永久删除「{name}」及其凭据。此操作无法撤销。",
          $"Permanently delete {name} and its credentials from the database? This can't be undone.");

    public static string BackendSwitchedTo(string backend) =>
        T($"已临时切换至 {backend}", $"Switched to {backend} for now");

    public static string BackendSwitchNotice(string until, string backend) =>
        T($"原后端重复返回 403，当前账号在 {until} 前临时使用 {backend}。手动改选后端、清除冷却或重置账号会提前解除。",
          $"The original backend kept returning 403, so this account uses {backend} until {until}. Choosing a backend, clearing the cooldowns or resetting the account ends this early.");

    public static string VaultExportedDetail(long count, string size) =>
        T($"已加密导出 {count} 个账号（{size}）。", $"Exported {Locale.Plural(count, "account")}, encrypted ({size}).");

    public static string VaultImportedDetail(long count) =>
        T($"已合并 {count} 个账号。", $"Merged {Locale.Plural(count, "account")}.");

    public static string TargetGatewayNotConnected(string name) =>
        T($"目标网关“{name}”未连接。", $"The target gateway {name} isn't connected.");

    public static string AccountsSyncedDetail(long count, string gateway) =>
        T($"已加密同步 {count} 个账号到“{gateway}”，凭据不落盘。",
          $"Synced {Locale.Plural(count, "account")} to {gateway}, encrypted; credentials never touched the disk.");

    public static string ConfirmedAs(string email) => T($"已确认：{email}", $"Confirmed: {email}");

    public static string VerifiedAndImported(long count) =>
        T($"已验证并导入 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"Verified and imported {Locale.Plural(count, "account")}");

    public static string ImportedAccounts(long count) =>
        T($"已导入 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"Imported {Locale.Plural(count, "account")}");

    // Batch selection and actions
    public static string BatchActions => T("批量操作", "Batch actions");
    public static string SelectAllVisible => T("全选当前列表", "Select all visible");
    public static string ClearSelection => T("取消选择", "Clear selection");
    public static string BatchEnable => T("启用", "Enable");
    public static string BatchDisable => T("禁用", "Disable");
    public static string BatchClearCooldowns => T("清冷却", "Clear cooldowns");
    public static string BatchSetBackend => T("设置后端", "Set backend");
    public static string BatchSyncToGateway => T("同步到网关", "Sync to gateway");
    public static string BatchDeleteTitle => T("删除所选账号", "Delete selected accounts");
    public static string BatchEnabling => T("正在启用账号", "Enabling accounts");
    public static string BatchDisabling => T("正在禁用账号", "Disabling accounts");
    public static string BatchClearingCooldowns => T("正在清除冷却", "Clearing cooldowns");
    public static string BatchDeleting => T("正在删除账号", "Deleting accounts");
    public static string BatchExportingVault => T("正在导出 .ais2vault", "Exporting .ais2vault");
    public static string BatchOpEnable => T("批量启用", "Batch enable");
    public static string BatchOpDisable => T("批量禁用", "Batch disable");
    public static string BatchOpClearCooldowns => T("批量清除冷却", "Batch clear cooldowns");
    public static string BatchOpSetBackend => T("批量设置后端", "Batch set backend");
    public static string BatchOpDelete => T("批量删除", "Batch delete");

    public static string BatchSelectedCount(int count) =>
        T($"已选 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"{Locale.Plural(count, "account")} selected");

    public static string BatchDeleteMessage(int count) =>
        T($"将从数据库中永久删除所选的 {count.ToString(CultureInfo.InvariantCulture)} 个账号及其凭据。此操作无法撤销。",
          $"Permanently delete the {Locale.Plural(count, "selected account")} and their credentials from the database? This can't be undone.");

    public static string BatchSettingBackend(string backend) =>
        T($"正在设置后端为 {backend}", $"Setting backend to {backend}");

    public static string BatchSyncingToGateway(string gateway) =>
        T($"正在同步到“{gateway}”", $"Syncing to {gateway}");

    public static string BatchProgress(string action, int completed, int total) =>
        T($"{action}（{completed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}）…",
          $"{action} ({completed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)})…");

    public static string BatchEnabledTitle(int count) =>
        T($"已启用 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"Enabled {Locale.Plural(count, "account")}");

    public static string BatchDisabledTitle(int count) =>
        T($"已禁用 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"Disabled {Locale.Plural(count, "account")}");

    public static string BatchCooldownsClearedTitle(int count) =>
        T($"已清除 {count.ToString(CultureInfo.InvariantCulture)} 个账号的冷却", $"Cleared cooldowns for {Locale.Plural(count, "account")}");

    public static string BatchBackendUpdatedTitle(int count, string backend) =>
        T($"已将 {count.ToString(CultureInfo.InvariantCulture)} 个账号的后端设为 {backend}",
          $"Set backend to {backend} for {Locale.Plural(count, "account")}");

    public static string BatchDeletedTitle(int count) =>
        T($"已删除 {count.ToString(CultureInfo.InvariantCulture)} 个账号", $"Deleted {Locale.Plural(count, "account")}");

    public static string BatchPartialFailureTitle(string operation, int succeeded, int failed) =>
        T($"{operation}部分失败：成功 {succeeded.ToString(CultureInfo.InvariantCulture)} 个，失败 {failed.ToString(CultureInfo.InvariantCulture)} 个",
          $"{operation} partially failed: {succeeded.ToString(CultureInfo.InvariantCulture)} succeeded, {failed.ToString(CultureInfo.InvariantCulture)} failed");

    public static string BatchAllFailedTitle(string operation, int failed) =>
        T($"{operation}失败：{failed.ToString(CultureInfo.InvariantCulture)} 个账号均未成功",
          $"{operation} failed for all {Locale.Plural(failed, "account")}");
}
