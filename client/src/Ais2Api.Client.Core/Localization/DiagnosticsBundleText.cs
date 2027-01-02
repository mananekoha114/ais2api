// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Localization;

/// <summary>Fixed texts of the diagnostics bundle, in both languages so a reader of either can use it.</summary>
public static class DiagnosticsBundleText
{
    public const string Readme = """
        ais2api 客户端诊断包
        ====================

        这个 zip 用于向开发者报告问题。

        内容：
        - summary.txt：摘要，与“复制摘要”相同。
        - description.txt：你填写的问题描述（填写了才有，原样写入）。
        - gateway/report.json：网关的安全诊断报告，只含白名单字段，包括最近的故障和事件时间线。
        - client/environment.json：系统、架构、运行时、界面语言和连接状态。
        - client/settings.json：客户端设置（不含窗口位置）。
        - client/workspace.json：各网关的类型、连接状态和最近的错误；不含名称、地址和路径。
        - client/events.jsonl：客户端事件记录。
        - client/crashes/：最近的崩溃报告。
        - logs/：网关日志的尾部片段（导出时可以不勾选）。
        - manifest.json：每个文件的状态（ok、skipped:原因、error:代码）以及可用的限时调试日志元数据（debug_logging）。

        不含：Cookie、API 密钥、管理密钥、凭据库、原始配置文件、数据库和请求内容。

        注意：网关报告按白名单生成。客户端记录、日志片段和错误信息按规则脱敏
        （邮箱、账号 ID、密钥、地址、IP、用户目录等），只能尽力而为。
        发到公开场合之前请自己检查一遍。

        ais2api client diagnostics bundle
        =================================

        This zip is for reporting a problem to the developer.

        Contents:
        - summary.txt: the summary, the same as "Copy summary".
        - description.txt: your description of the problem (only if you wrote one, as written).
        - gateway/report.json: the gateway's safe diagnostics report, allowlisted fields only,
          including recent failures and the event timeline.
        - client/environment.json: system, architecture, runtime, UI language and connection state.
        - client/settings.json: client settings (without the window position).
        - client/workspace.json: each gateway's kind, connection state and last error; no names,
          addresses or paths.
        - client/events.jsonl: the client's event records.
        - client/crashes/: recent crash reports.
        - logs/: the ends of the gateway's logs (optional when exporting).
        - manifest.json: the status of each file (ok, skipped:reason, error:code) and debug_logging metadata when available.

        Not included: cookies, API keys, the admin key, the credential vault, raw configuration
        files, databases and request contents.

        Note: the gateway report is built from an allowlist. Client records, log excerpts and error
        messages are redacted by pattern (emails, account IDs, keys, addresses, IPs, home folders and
        so on), which is best effort. Check the files yourself before posting them publicly.

        """;
}
