<div align="center">

<img src="docs/logo.svg" width="96" alt="RouteSplit logo">

# RouteSplit

**按域名、IP 或进程拆分 Windows 流量，同时使用两条网络。**

只把你选择的流量交给第二条网络，其余流量继续走原来的线路。
无需 TUN/TAP、无需代理、无需抓包，也不需要为每个应用单独改配置。

[English](README.md) · [简体中文](README.zh-CN.md)

[![Release](https://img.shields.io/github/v/release/Litchi01421/RouteSplit?style=for-the-badge&logo=github)](https://github.com/Litchi01421/RouteSplit/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e?style=for-the-badge)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows)](https://github.com/Litchi01421/RouteSplit/releases)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4?style=for-the-badge&logo=dotnet)](BUILD.md)
[![Status](https://img.shields.io/badge/status-stable-22c55e?style=for-the-badge)](CHANGELOG.md)

[下载](#快速开始) · [工作原理](#工作原理) · [功能](#功能) · [从源码构建](BUILD.md) · [安全](SECURITY.md)

</div>

<p align="center">
  <img src="docs/screenshots/targets.png" width="860" alt="RouteSplit 分流目标页面">
</p>

> **一个服务、一张路由表、两条上行链路。** RouteSplit 以 Windows 服务运行，
> 通过 ETW 观察 DNS 和 TCP 连接归属，只为你选中的目标写入 `/32` 路由，
> 其余流量完全不受影响。

### V1.0.1 更新

- **仪表盘更快**：适配器枚举增加缓存，状态接口最多等待 1 秒；VPN 或虚拟网卡卡住时不会阻塞首屏。
- **更安全的分流**：默认网关、DNS、同网段地址和默认路由均受保护，不会被策略路由接管。
- **可靠的覆盖升级**：不再删除正在运行的 EXE，而是先把旧文件改名，再放入新文件；
  升级失败会自动恢复上一版服务。
- **公共桌面快捷方式**：安装和升级后自动创建，所有本机用户都能看到。
- **软件内一键卸载**：设置 → 后台服务 → 卸载，可选择是否同时删除配置和日志。
- **更简洁的代码**：只维护当前配置和路由，不包含内置排除模板或旧版迁移路径。

---

## RouteSplit 是什么？

很多“双网”工具会创建虚拟网卡、拦截数据包或启动本地代理。它们能工作，
但也会改变所有应用访问网络的方式。

RouteSplit 选择更轻、更透明的路径：

- **使用 Windows 路由表**——和 `route.exe` 是同一套机制。
- **没有虚拟网卡、没有代理**——应用仍然使用普通 socket。
- **按域名、IP 或进程**——规则是一条路由，不是全局开关。
- **两条网关同时可用**——有线 + Wi-Fi、办公网 + 家庭网、本地 + 远程。
- **控制面只在本机**——UI 访问 `127.0.0.1`，不需要云端账号。
- **日常使用无需管理员**——只有安装、升级、卸载服务时需要一次 UAC。

### 为真实的双网环境而设计

| 场景 | 主网关 | 次网关 | 示例目标 |
|---|---|---|---|
| 公司有线网 + Wi-Fi | 以太网 | Wi-Fi | `internal.company.com` → 有线 |
| 家庭宽带 + 第二运营商 | 家庭路由 | LTE / 随身路由 | `*.lab.example` → LTE |
| 国内 / 海外分流 | 本地宽带 | 远程网关 | `github.com` → 远程 |
| 微服务本地调试 | 公司网络 | 开发网络 | `api.example.com` → 开发 |
| 单应用隔离 | 默认网络 | 测试网络 | `idea64.exe` → 测试网络 |

---

## 工作原理

```mermaid
flowchart LR
    A[应用程序] --> B[Windows DNS + TCP 协议栈]
    B --> C[RouteSplit 服务]
    C --> D{策略引擎}
    D -->|域名 / IP / 进程| E[主网关]
    D -->|选中的目标| F[次网关]
    E --> G[默认网络]
    F --> H[第二条网络]
```

1. 服务通过 **ETW** 观察 DNS 查询，并跟踪 TCP 连接归属。
2. 命中规则的目标被解析为 IPv4 地址。
3. RouteSplit 通过指定网关添加一条 `/32` 主机路由。
4. 周期对账保持路由有效，并清理过期条目。
5. 次网关不可用时，目标可以自动回退到主网关；恢复后再切回次网关。

UI 是由本机服务提供的普通本地 Web 应用，可以从开始菜单打开，也可以直接
运行程序；不需要浏览器扩展或额外服务器。

---

## 功能

| 模块 | 能力 |
|---|---|
| **分流目标** | 域名、IPv4 / CIDR、进程；可选子域名匹配和 `*.example.com` 通配符。 |
| **排除规则** | 让指定域名不参与分流，可选写入 hosts 固定真实 IP。 |
| **路由控制** | 每目标指定主/次网关，支持路由 TTL、数量上限和周期对账。 |
| **故障转移** | 健康探测（auto / ping / DNS / TCP）、失败/恢复阈值、自动回退主网关。 |
| **进程规则** | 把指定进程固定到某个网关；可选强制重连已有 TCP 连接。 |
| **网络变化** | 自动跟随 DHCP 网关变化，无需重跑向导。 |
| **可观测性** | 实时 DNS 决策、路由表、滚动日志、历史日志归档浏览。 |
| **诊断** | 一键导出 JSON 诊断包，包含配置、引擎、ETW、hosts、网卡、路由和服务状态。 |
| **维护** | 覆盖升级与自动回滚、公共桌面快捷方式、软件内一键卸载。 |
| **使用体验** | 中英文界面、首次配置向导、一键应用、服务开机自启。 |

### 默认的安全边界

- DNS 基础设施地址（根 DNS、自定义 DNS、网卡 DNS）不会被写成策略路由。
- 次网关 DNS 查询失败后，不会残留一条把 DNS 黑洞化的路由。
- 从休眠/锁定恢复时，会丢弃过期 ETW 事件并短暂暂停实时路由，避免路由表风暴。
- 所有路由都带归属记录；卸载时只清理本程序创建的路由。
- 升级时先复制、再改名、最后替换，不会因为 EXE 被占用而失败。

---

## 快速开始

### 1. 下载

从最新 Release 下载：

- [**RouteSplit Releases**](https://github.com/Litchi01421/RouteSplit/releases)
- `RouteSplit.V1.0.1.exe`——单文件原生程序
- `RouteSplit-v1.0.1-win-x64.zip`——便携包，含 README 和校验和

**系统要求：** Windows 10/11 x64。受支持的 Windows 自带 .NET Framework 4.x，
不需要额外安装 SDK 或运行时。

### 2. 安装一次

运行程序并同意一次 UAC。安装程序会：

- 如果已存在 `RouteSplit` 服务，先停止并替换；
- 以自动启动方式安装服务；
- 创建开始菜单和公共桌面快捷方式；
- 配置保存在 `%ProgramData%\RouteSplit`；
- 打开本地 UI。

后续版本使用同一个程序完成覆盖升级：先复制新文件，再给被占用的旧文件改名，
最后把新文件移动到位；任一步失败都会恢复上一版服务。

服务随 Windows 启动，不会出现控制台窗口、计划任务或 PowerShell 窗口。

### 3. 运行配置向导

选择：

- **主网卡/主网关**：正常上网线路；
- **次网卡/次网关**：用于分流线路；
- 可选的网卡跃点、自定义 DNS 和开机选项。

### 4. 添加分流目标

打开 **分流目标 → 添加目标**，选择：

- 域名（`api.example.com`）、IP/网段（`203.0.113.0/24`）或进程；
- 使用哪个网关；
- 是否同时匹配子域名。

点击 **保存** 和 **立即应用**。RouteSplit 会解析目标并写入路由，仪表盘会显示
应用结果。

### 5. 验证

在 **路由表** 页面查看当前托管路由，或在终端运行 `route print`。
**诊断 → 导出** 会生成支持包，其中不包含认证 token。

---

## 日常使用

| 操作 | 需要管理员？ |
|---|---|
| 打开 UI | 否 |
| 添加/编辑/删除目标 | 否 |
| 修改网关/探测设置 | 否 |
| 应用路由、查看日志、导出诊断 | 否 |
| 安装 / 升级 / 卸载服务 | 是，一次 UAC |

UI 只监听回环地址。访问 token 保存在 `%ProgramData%\RouteSplit\ipc.json`，
服务启动时重新生成。

### 升级与卸载

- **升级**：运行新版本并同意一次 UAC。安装器停止服务、给旧 EXE 改名、放入新
  EXE，再启动服务；如果失败会恢复上一版服务。
- **桌面快捷方式**：安装和升级都会创建
  `C:\Users\Public\Desktop\RouteSplit.lnk`，所有本机用户可见。
- **卸载**：使用 **设置 → 后台服务 → 卸载**，或开始菜单中的卸载快捷方式。
  默认保留配置和日志；勾选删除选项（或命令行 `--remove-data`）才会删除。

---

## 命令行

```text
RouteSplit.exe --install        安装或升级服务（UAC）
RouteSplit.exe --uninstall      卸载服务，保留用户数据
RouteSplit.exe --uninstall --remove-data
                               卸载服务并删除 RouteSplit 数据
RouteSplit.exe --selftest [文件] 运行内置检查后退出
RouteSplit.exe --version        输出版本和通道
```

也可以在软件内卸载：**设置 → 后台服务 → 卸载**。卸载程序会在后台清理
本程序创建的路由和快捷方式；删除配置和日志是可选操作。

---

## 配置

配置文件位于 `%ProgramData%\RouteSplit\config.json`。

| 设置 | 默认值 | 作用 |
|---|---:|---|
| 路由 TTL | 1800 秒 | 动态路由的基础生存时间 |
| 路由数量上限 | 300 | 托管路由安全上限 |
| 对账间隔 | 300 秒 | 路由表周期校准间隔 |
| 次网关探测间隔 | 8 秒 | 健康检查周期（3–120 秒） |
| 连续失败阈值 | 2 | 连续失败多少次后回退 |
| 连续恢复阈值 | 2 | 连续成功多少次后切回 |
| 探测方式 | `auto` | `auto`（ping → DNS）、`ping`、`dns` 或 `tcp` |
| 探测域名 | `www.baidu.com` | DNS 探测使用的域名 |
| TCP 探测端口 | 53 | TCP 探测使用的端口 |
| 动态路由存活时间 | 3600 秒 | 通配符/观察 IP 路由的 TTL |
| 同步 hosts 排除块 | 开 | 把排除域名固定到真实 IP |
| 自动跟随网关变化 | 开 | 自动跟随 DHCP 网关变化 |

这些值可以在 **设置 → 引擎与分流** 中修改，也可以通过本地 API 修改。

---

## 从源码构建

项目刻意保持“用 Windows 自带 C# 编译器即可构建”：不需要 .NET SDK、
NuGet restore 或联网。

```bat
build.cmd
bin\RouteSplit.exe --selftest
```

更完整的依赖、CI、发布打包和源码目录说明见 [BUILD.md](BUILD.md)。
当前版本在 Windows 10/11 x64 上使用系统自带的 .NET Framework 编译器构建和测试。

---

## 安全模型

RouteSplit 以 **LocalSystem** 服务运行，因为修改路由表需要管理员权限。
控制面是仅回环监听的 HTTP 服务，配有每次安装生成的 token。UI 是本地 HTML
应用；没有远程服务、遥测或云端账号。

- token 文件按设计允许本机用户读取；不要把端口暴露到网络。
- 安装/升级/卸载需要管理员批准。
- 诊断包包含配置和网络元数据，但不包含 token。
- 漏洞报告和加固建议见 [SECURITY.md](SECURITY.md)。

---

## 已知限制

- **只支持 IPv4。** 目前没有实现 IPv6 路由。
- **进程规则覆盖连接归属，不是所有传输层。** TCP 连接可以在切换时强制重连；
  UDP/QUIC 流量不会被逐条定向。
- **通配符域名是尽力而为。** 它依赖已观察到的 DNS 地址；对稳定性要求高时，
  优先使用精确域名。
- **这是路由工具，不是 VPN。** 绕过 Windows 解析器的应用（例如某些 DoH/DoQ
  客户端或写死 IP 的程序）可能不会遵循域名规则。
- **第三方依赖仍然存在。** 一个被分流的域名仍可能加载其他未列入目标的主机资源。
- **没有 TUN/TAP 或代理。** RouteSplit 只改路由，不检查或解密流量。

---

## 相关项目

| 项目 | 侧重点 | RouteSplit 的不同 |
|---|---|---|
| [HypoMux](https://github.com/Hypostasis-Cat/HypoMux) | 多网卡聚合与智能流量调度（Go/Wails） | RouteSplit 是原生 Windows 服务，直接使用系统路由表，不依赖 Wails 运行时。 |
| [NetRedirector](https://github.com/tokyoxpa3/NetRedirector) | 基于 WinDivert 的多进程、多网卡路由与故障转移 | RouteSplit 不抓包，也不创建虚拟网卡。 |
| [GateShift](https://github.com/ourines/gateshift) | OpenWrt 旁路由的网关切换 | RouteSplit 让两条网关同时在线，并按目标分流。 |
| [bindip](https://github.com/katlogic/bindip) | 把应用绑定到指定网卡 | RouteSplit 在路由/DNS 层工作，支持域名和进程。 |
| [Bifrost](https://github.com/bifrost-proxy/bifrost) | Rust 编写的高性能代理服务器 | RouteSplit 不是代理；应用仍然使用普通 socket。 |

如果还有类似项目，欢迎开 issue 补充。

---

## 参与贡献

欢迎提交 issue、测试反馈和 pull request。请先阅读
[CONTRIBUTING.md](CONTRIBUTING.md) 和 [SECURITY.md](SECURITY.md)。
反馈路由问题时，请附上 RouteSplit 版本、Windows 版本、网卡拓扑，以及已移除
敏感信息的诊断导出。

---

## 许可证

[MIT](LICENSE) © RouteSplit contributors。

RouteSplit 是独立开源项目，与 Microsoft、JetBrains、腾讯或任何网络服务商无关。
