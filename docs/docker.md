# Docker 部署

本文说明如何构建、运行和升级 ais2api 容器镜像。镜像以 Debian 13 为运行时，提供 `linux/amd64` 与 `linux/arm64` 两种架构。容器默认使用 Camoufox（Firefox 身份），第一次启动时下载到数据卷。

## 构建

在仓库根目录执行：

```sh
docker build -t ais2api:local .
```

构建分为依赖层和源码层。依赖层按 `vcpkg.json` 的固定 baseline 安装；源码层编译程序并嵌入 Web 控制台。修改源码不会重新编译 vcpkg 依赖。构建脚本按目标架构选择 vcpkg triplet；镜像构建不重复运行 CTest，测试由现有 CI 覆盖。

默认按当前主机架构构建。发布流程使用 GitHub 的 amd64 与 arm64 原生 runner；在 x86_64 主机上交叉构建 arm64 需要 QEMU binfmt，编译在模拟下运行，耗时明显更长。

内存较小的主机可以限制并行编译：

```sh
docker build --build-arg BUILD_JOBS=2 -t ais2api:local .
```

在 x86_64 主机上构建 arm64 镜像时，先注册 QEMU，并使用 `docker-container` 驱动：

```sh
docker run --privileged --rm tonistiigi/binfmt --install arm64
docker buildx create --name ais2api-builder --driver docker-container --use
docker buildx build --platform linux/arm64 -t ais2api:arm64 --load .
```

原生 arm64 主机不需要 QEMU 或单独的 builder，直接执行 `docker build` 即可。

## 运行

```sh
docker run -d --name ais2api \
  -p 18451:18451 \
  -v "$PWD/data:/data" \
  --shm-size=1g \
  ais2api:local
```

首次启动会在数据目录生成 `config.json`，把 Camoufox（约 1.3 GB）下载到 `data/runtime/camoufox/`，并在容器日志中打印随机生成的管理密码：

```sh
docker logs ais2api 2>&1 | grep 'generated management password'
```

这个密码同时保存在 `config.json` 的 `admin_key` 中，用它登录 Web 控制台。打开 `data/config.json`，设置 API Key：

```json
{
  "api_key": "换成你自己的长随机字符串"
}
```

重启容器：

```sh
docker restart ais2api
```

浏览器访问 `http://127.0.0.1:18451/`。接口地址：

| 用途 | 地址 |
|---|---|
| Web 控制台 | `http://127.0.0.1:18451/` |
| Gemini 原生接口 | `http://127.0.0.1:18451/v1beta` |
| OpenAI 兼容接口 | `http://127.0.0.1:18451/v1` |

也可以使用仓库根目录的 `compose.yaml`：

```sh
docker compose up -d --build
```

### 管理密码

容器不使用原生安装的默认管理密码 `admin`。程序只允许本机和局域网来源使用默认密码，但在 Docker Desktop、rootless Docker 或经 `docker-proxy` 转发（例如 IPv6 客户端访问 IPv4 网桥）时，远端请求会以私有地址进入容器，这项限制无法区分来源。因此入口脚本在首次创建配置时：

- 未设置 `AIS2API_ADMIN_KEY`：生成 48 位十六进制随机密码写入 `admin_key`，并打印到容器日志；
- 已设置 `AIS2API_ADMIN_KEY`：使用该值。设为空字符串表示关闭 HTTP 管理。

已有的 `config.json` 不受影响。用旧镜像创建、仍是 `admin` 的配置，请在控制台修改密码或直接编辑 `admin_key`。

`-p 18451:18451` 会在宿主机所有网卡上开放端口。只在本机使用时，改为 `-p 127.0.0.1:18451:18451`（`compose.yaml` 中同理）。

### 非 root 运行与命令透传

镜像内置系统用户与组 `ais2api`（固定 UID/GID `10001:10001`）：

- **自适应降权（默认）**：容器以 root 进入入口脚本后，仅在数据目录或配置目录属主不符时自动修正为 `10001:10001`（保证从 `v0.3.0` 存量 root 数据卷或宿主机绑定挂载无缝升级），随后立即通过 `setpriv` 降权至 `10001:10001` 执行 `ais2api`、Camoufox 与传入命令。
- **直接 `--user` 运行**：也支持直接传 `--user 10001:10001`（或其他非 root UID/GID，含 Kubernetes `runAsNonRoot: true`）；此时入口脚本跳过 `chown` 与 `setpriv` 直接执行，需确保宿主机挂载的 `/data` 对该 UID 可写。

入口脚本完整透传命令行参数（`"$@"`）：

```sh
# 直接执行 ais2api 子命令（无需 --entrypoint，不触发自动 init/setup）
docker run --rm ais2api:local help
docker run --rm -v "$PWD/data:/data" ais2api:local doctor --config /data/config.json

# 传 - 开头的选项时附加到 ais2api serve；传其他外部命令（如 id、sh）时直接执行
docker run --rm ais2api:local id
```

## 数据目录

| 路径 | 内容 |
|---|---|
| `/data/config.json` | 配置，包含明文密钥 |
| `/data/state.sqlite3` | 账号、Cookie、冷却状态与旧版统计 |
| `/data/usage.sqlite3` | 请求记录、累计用量、价格缓存与已保存的模型清单 |
| `/data/management.log` | 管理日志 |
| `/data/logs/` | 浏览器日志 |
| `/data/runtime/` | 浏览器资料目录与下载缓存 |

`serve` 的请求日志写到标准输出，用 `docker logs ais2api` 查看。挂载 `/data` 后，删除并重建容器不会丢失账号和配置。

容器不读取原 Python 项目的数据目录，也没有自动迁移。旧账号需要转换成 `accounts import` 的凭据包后重新导入；旧的 `stats.json`、`rotator_state.json` 和 `config.yaml` 不会迁移。

## 配置

镜像设置 `AIS2API_BIND=0.0.0.0` 和 `AIS2API_DATA_DIR=/data`。这些值会覆盖配置文件中的同名字段；需要按配置文件监听时，移除对应环境变量。

| 变量 | 作用 |
|---|---|
| `AIS2API_BIND` | 监听地址，镜像默认为 `0.0.0.0` |
| `AIS2API_PORT` | 监听端口，默认 `18451` |
| `AIS2API_API_KEY` | 生成与模型接口的 API 密钥（可选，通过环境变量注入时仅本次运行生效，不写回 `config.json`） |
| `AIS2API_ADMIN_KEY` | 管理控制台密码；首次启动未设置时随机生成，见[管理密码](#管理密码) |
| `AIS2API_COOKIE_IMPORT_KEY` | userscript Cookie 导入使用的独立密钥（可选，仅本次运行生效） |
| `AIS2API_DEFAULT_ACCOUNT_BACKEND` | 新账号与默认路由的浏览器后端（`auto` / `camoufox` / `spidermonkey`，默认 `auto`） |
| `AIS2API_BROWSER_IDLE_SECONDS` | 浏览器连续空闲多少秒后自动释放以降低 CPU 与内存占用（`0` 或 `10`–`86400`；程序默认 `0`，`compose.yaml` 默认设为 `300`） |
| `AIS2API_BROWSER_EXECUTABLE` | 浏览器可执行文件 |
| `AIS2API_PROXY` | 上游代理 |
| `AIS2API_HEADLESS` | 是否无界面运行，默认 `true` |
| `AIS2API_GITHUB_MIRROR` | GitHub 下载镜像（前缀或 `{url}` 模板），用于加速 `setup` 下载运行时与目录更新，保持 SHA-256 校验 |
| `AIS2API_PRICING_URL` | 参考价格目录 URL；设为空字符串 `""` 启用**离线模式**（仅使用内嵌快照，不发外网请求） |
| `AIS2API_QUOTA_URL` | 每日额度表 URL；设为空字符串 `""` 启用**离线模式**（仅使用内嵌快照，不发外网请求） |
| `AIS2API_SKIP_SETUP` | 设为 `1`/`true`/`yes`/`on`（不区分大小写）时跳过首次启动的自动 `setup`（适合已预置运行时或快速启动验证） |
| `AIS2API_SETUP_BACKEND` | 指定首次自动 `setup` 准备的后端，可选 `camoufox` 或 `spidermonkey`（设为 `spidermonkey` 仅下载轻量的 `fpgen` 模型并跳过约 1.3 GB 的 Camoufox；非法值会直接报错退出） |
| `AIS2API_CONFIG_FILE` | 容器入口使用的配置文件路径，默认 `$AIS2API_DATA_DIR/config.json`，程序本身没有这个变量 |

`api_key` 和 `cookie_import_key` 既可通过上述环境变量注入，也可直接写入 `/data/config.json`。完整环境变量列表见 [配置参考](configuration.md#环境变量与命令行参数)。修改配置文件后可重启容器，或在服务运行时执行热加载：

```sh
docker exec ais2api /app/bin/ais2api config reload --config /data/config.json
```

示例：使用环境变量注入密钥、指定 SpiderMonkey 后端、配置 GitHub 镜像并开启目录离线模式：

```sh
docker run -d --name ais2api \
  -p 127.0.0.1:18451:18451 \
  -v "$PWD/data:/data" \
  -e AIS2API_API_KEY="replace-with-strong-api-key" \
  -e AIS2API_COOKIE_IMPORT_KEY="replace-with-strong-import-key" \
  -e AIS2API_DEFAULT_ACCOUNT_BACKEND="spidermonkey" \
  -e AIS2API_SETUP_BACKEND="spidermonkey" \
  -e AIS2API_GITHUB_MIRROR="https://mirror.example/" \
  -e AIS2API_PRICING_URL="" \
  -e AIS2API_QUOTA_URL="" \
  --shm-size=1g \
  ais2api:local
```

健康检查每 30 秒通过 `curl --noproxy '127.0.0.1,localhost'` 请求本地 `/health`（不受容器代理环境变量干扰），并提供 300 秒启动宽限期（`--start-period=300s`）以容纳首次下载 Camoufox。通过 `AIS2API_PORT` 修改容器内端口时，健康检查会跟随；只修改配置文件中的端口时，需要同时覆盖镜像的健康检查。

## 浏览器

### Camoufox

新容器默认使用 Camoufox，一个 Firefox 后端（见 [按账号选择后端](browser.md#按账号选择后端)）。它同时支持 amd64 和 arm64 镜像。

- 镜像不含 Camoufox 本身（约 1.3 GB），只带运行它所需的系统包，包括 Xvfb。
- 默认后端为 `camoufox`，或者有账号使用 Firefox 后端时，入口脚本会在启动服务前把 Camoufox 安装到 `/data/runtime/camoufox/`，并用本地页面验证一次。
  - 第一次启动要下载约 1.3 GB，之后复用。
  - 若只需进程内 SpiderMonkey 后端，可设置 `AIS2API_SETUP_BACKEND=spidermonkey`，首次启动将只准备 `fpgen` 模型并跳过 Camoufox 下载；已提前准备好运行时或不需要自动准备时，可设置 `AIS2API_SKIP_SETUP=1`。
  - 安装失败时服务照常启动，但不就绪；在容器里运行 `ais2api browser update camoufox --yes` 可以重试。
- Firefox 需要较大的共享内存，请加上 `--shm-size=1g`（`compose.yaml` 已设置 `shm_size`）。

### 无 GPU 服务器的低 CPU 调优

在没有独立 GPU 的 Linux 服务器或容器中，Camoufox 通过 Xvfb 与软件渲染维持 Firefox 158 WebGL 指纹一致性；页面长期常驻时会产生额外的后台渲染与内存开销。可按使用场景选择以下配置：

- **空闲自动回收（`compose.yaml` 默认开启）**：仓库自带的 `compose.yaml` 默认设置 `AIS2API_BROWSER_IDLE_SECONDS: "300"`（空闲 5 分钟）。服务在队列空闲到期后会先写回最新 Cookie，再关闭 Camoufox 与 Xvfb 子进程，让容器空载 CPU 接近 0%，并在新请求到达时自动重新拉起。使用 `docker run` 时可按需加上 `-e AIS2API_BROWSER_IDLE_SECONDS=300`；如果希望浏览器始终保持热启动，将其设为 `0` 即可。
- **纯进程内 SpiderMonkey 后端**：如果希望在无 GPU 环境下进一步降低 CPU 与磁盘/内存占用，可同时设置 `AIS2API_DEFAULT_ACCOUNT_BACKEND=spidermonkey` 与 `AIS2API_SETUP_BACKEND=spidermonkey`（首次启动仅准备轻量 `fpgen` 模型并跳过约 1.3 GB 的 Camoufox 下载）。

## 发布镜像

`.github/workflows/docker.yml` 在 amd64 与 arm64 原生 runner 上分别构建并运行冒烟测试：PR 仅在容器或网关/WebUI 相关路径变更时触发且只构建不推送，并通过 GHCR registry cache（`buildcache-amd64` / `buildcache-arm64`）复用构建层。推送到 `main`、标签或手动触发时，先把各架构镜像推送到 `ghcr.io/mananekoha114/ais2api`，再合并为 multi-arch manifest。

首次推送后，在 GitHub 的 Packages 设置中把镜像可见性改为 public，否则匿名用户需要先 `docker login ghcr.io`。

## 升级

使用已发布镜像：

```sh
docker compose pull
docker compose up -d
```

使用本地构建：

```sh
docker build -t ais2api:local .
docker rm -f ais2api
docker run -d --name ais2api \
  -p 18451:18451 \
  -v "$PWD/data:/data" \
  ais2api:local
```

`/data` 保留配置、账号与统计。升级前先停止旧容器，让浏览器子进程正常退出。

## 限制

- 提供 `linux/amd64` 与 `linux/arm64` 镜像。
- 服务与浏览器默认以非 root 用户 `ais2api`（UID/GID `10001:10001`）运行：入口脚本仅在必要时修正 `/data` 属主后通过 `setpriv` 降权，也支持 `--user` 直接以非 root 启动；容器内无浏览器系统沙箱，由容器隔离层提供隔离。
- 容器没有系统 D-Bus，浏览器或 Xvfb 日志可能会提示总线不可用，不影响 BiDi 与生成。
- 生成请求串行处理，超过队列上限返回 `429 queue_full`。
- 构建和冒烟测试只验证程序启动、配置生成、随机管理密码、嵌入式 Web 控制台和 `/health`，不验证 Google 登录、账号探测或真实生成。Camoufox 的首次安装由 `camoufox-runtime.yml` 单独验证（见 [持续集成](platforms.md#持续集成)）。
