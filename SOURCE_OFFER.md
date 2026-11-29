# MPL-2.0 源代码获取声明（Source Code Offer）

本发行包包含受 **Mozilla Public License Version 2.0（MPL-2.0）** 许可覆盖的可执行程序与运行时组件。依据 MPL-2.0 第 3.2 条（Distribution of Executable Form），接收 `ais2api` 或 `ais2api-client` 可执行分发包的任何用户均可通过下文公开渠道免费获取对应版本的完整源代码形式（Corresponding Source Form），许可全文见随包分发的 [LICENSE](LICENSE)（安装路径：`share/doc/ais2api/LICENSE`）。

> **English Notice (MPL-2.0 Section 3.2):**
> This distribution contains Executable Form components covered by the Mozilla Public License, v. 2.0 (MPL-2.0). Complete Corresponding Source Form for every MPL-2.0 covered component shipped in `ais2api` or `ais2api-client` packages is publicly available at no charge from the repositories and upstream archives listed below. The full license text is included in `LICENSE` (`share/doc/ais2api/LICENSE`), and third-party license notices are provided in `THIRD_PARTY_NOTICES.md` (`share/doc/ais2api/THIRD_PARTY_NOTICES.md`).

---

## 1. `ais2api` 与 `ais2api-client`（MPL-2.0）

- **官方源码仓库**：`https://github.com/mananekoha114/ais2api`
- **发布归档页面**：`https://github.com/mananekoha114/ais2api/releases`
- **获取方式**：
  1. 克隆仓库并检出与当前运行包对应的发布标签 `v<version>`（或对应的精确提交 SHA）：
     ```sh
     git clone https://github.com/mananekoha114/ais2api.git
     cd ais2api
     git checkout v<version>
     ```
  2. 或在 GitHub Releases 对应版本的 `Assets` 中直接下载源码压缩包（`Source code (zip)` / `Source code (tar.gz)`）。

---

## 2. SpiderMonkey `158.0.1` 静态引擎与嵌入补丁（MPL-2.0）

`ais2api` / `ais2api-client` 在受支持的原生平台上静态链接自编译的 Mozilla SpiderMonkey `158.0.1` JavaScript 引擎及其 C 嵌入接口层（`mozjs_shim`）。

- **构建配方与补丁仓库**：`https://github.com/mananekoha114/ais2api-spidermonkey`（锁定标签：`spidermonkey-158.0.1-r2`）
- **主仓镜像路径**：本项目的 `tools/spidermonkey/` 目录同步保留完整构建脚本、各平台 `mozconfig` 与全部补丁文件，包括：
  - `tools/spidermonkey/patches/0001-aistudio2api-embedding.patch`
  - `tools/spidermonkey/patches/0002-static-msvcrt.patch`
  - `tools/spidermonkey/patches/0003-android-ndk-r27-standalone-js.patch`
  - 嵌入接口层源码位于主仓 `waa/third_party/aistudio2api/mozjs/`
- **Mozilla 上游完整源码归档**：
  - `https://archive.mozilla.org/pub/firefox/releases/158.0.1/source/firefox-158.0.1.source.tar.xz`
  - 官方校验清单：`https://archive.mozilla.org/pub/firefox/releases/158.0.1/SHA512SUMS`（构建脚本 `tools/spidermonkey/build-unix.sh` 与 `tools/spidermonkey/build-windows.sh` 自动按官方 `SHA512SUMS` 校验该源码包，SHA-512 为 `a5cc16a63f4b43f01bc26e2feb12e54e5281aebdc81775cbc0e8d77dd5ceefa5055e78d2a6ad54895c397d414d1fac13d49ddf28099f534269a6a166dedafa5e`，并记录于各预编译归档的 `BUILDINFO.json`；四平台预编译静态归档的 SHA-256 锁定在主仓 `scripts/spidermonkey.cmake` 中）
- **重现构建**：按 `tools/spidermonkey/README.md` 中的步骤，对上述 Firefox `158.0.1` 官方源码包应用 `tools/spidermonkey/patches/*.patch` 并执行对应平台构建脚本即可得到等价静态库。

---

## 3. Camoufox 浏览器运行时 `158.0.1-beta.41`（MPL-2.0）

Windows 与 Linux 桌面端跨平台客户端开箱即用发行包（`ais2api-client`）在 `bin/camoufox-runtime/<version>-<platform>/` 目录下随包附带经过 SHA-256 校验的 Camoufox 浏览器运行时（独立轻量 CLI 发行包 `ais2api` 不附带此目录，仅通过 `ais2api setup` 按需下载）。

- **上游官方源码仓库**：`https://github.com/daijro/camoufox`
- **对应源码标签**：`v158.0.1-beta.41`（与包内 `bin/runtime-manifest.json` 的 `camoufox.version` 一致）
- **Mozilla 上游基础源码归档**：
  - `https://archive.mozilla.org/pub/firefox/releases/158.0.1/source/firefox-158.0.1.source.tar.xz`
- **打包与无修改声明**：
  - 随包附带的 `bin/camoufox-runtime/<version>-<platform>/` 直接解压自上游官方 Release 压缩包（原始压缩包下载地址与 SHA-256 锁定在 `bin/runtime-manifest.json` 中）。
  - 打包过程仅按目录内 `.ais2api-runtime.json`（`skipped` / `kept` 字段）记录的规则，跳过 `addons/UBO`（uBlock Origin 扩展）以及当前平台无需使用的内置字体与 `fontconfig` 子目录。
  - **对 Camoufox 的任何可执行文件与动态/静态库未作任何源码修改或二进制修改**（zero source or binary modifications）。

---

## 4. 其他非 MPL-2.0 第三方组件

本发行包同时包含若干采用 MIT、Apache-2.0、BSD、Boost、Unicode 等开源许可的第三方组件；这些组件保留其各自上游许可与版权声明，不因 `ais2api` 采用 MPL-2.0 而改变。完整清单与许可证文本见：

- [NOTICE](NOTICE)（安装路径：`share/doc/ais2api/NOTICE`）
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)（安装路径：`share/doc/ais2api/THIRD_PARTY_NOTICES.md`）
- `share/doc/ais2api/licenses/` 与 `share/licenses/ais2api-dependencies/`
