# chattop

一款按《chattop 项目方案》实现的类经典 QQ 9.0 的即时聊天软件：**Windows 桌面客户端（WPF）+ 云端转发服务（ASP.NET Core）**，零 NuGet 包，公网免费部署，账号体系带邮箱二验、恢复码、网页安全中心。

- 客户端：WPF / .NET 8，瘦长主窗口 + 文字标签 + 独立聊天窗，蓝白扁平
- 服务端：ASP.NET Core WebSocket 转发 + 账号接口 + 安全中心网页
- 账号库：Supabase 免费 Postgres（走 PostgREST，不引 Npgsql）
- 邮件：EmailJS REST API（凭据只在服务端）
- 聊天记录：**只存在你本机**，一会话一 JSON，导出 ZIP 即可换设备

## 功能

已实现：

| 模块 | 内容 |
|---|---|
| 账号 | 注册（邮箱验证码激活）、登录、密码登录 + 服务端校验、跨设备登录邮箱二验、忘记密码重置 |
| 安全 | HMAC 签名 token、踢下线（token 版本号自增）、紧急冻结（无需登录）、好友协助冻结、解冻（邮箱码 + 一次性恢复码 + 强制改密）、安全事件流水、设备列表 |
| 安全中心 | 纯网页，同一个服务下 `/security`：本人区 / 紧急冻结区 / 解冻，客户端按钮只用默认浏览器打开 |
| 通讯录 | 好友列表、备注名、资料卡、在线状态小圆点、签名 |
| 好友 | 申请 / 同意 / 拒绝（对方不在线会提示未送达） |
| 群聊 | 建群、邀请、同意、群消息 `toList` 群发、群成员本地各存一份 |
| 消息 | 单聊 / 群聊文字、左右分色气泡 + 时间戳、离线自动回复（即时回执） |
| 本地存储 | `_profile.json` / `_contacts.json` / `_groups.json` / 一会话一 JSON |
| 迁移 | 导出整包 ZIP、拖入窗口导入（合并去重 / 覆盖） |
| 体验 | 无边框自绘窗口、断线自动重连 + "连接中…"、在线/离线两态 |

未实现（方案里明确放到阶段 7 或不在范围内）：离线消息补拉、消息漫游、语音/视频通话、图片文件消息、消息撤回与已读回执、QQ 式装扮/空间/游戏中心等。

## 目录结构

```
chattop/
├── src/
│   ├── ChatTop.Shared/     协议与 DTO（客户端、服务端共用）
│   ├── ChatTop.Server/     服务端：账号、邮件、转发、安全中心
│   │   ├── Data/           IStore + Supabase(PostgREST) + 内存兜底
│   │   ├── Hub/            在线表、WebSocket 转发
│   │   ├── Services/       密码哈希、token、EmailJS、验证码票据
│   │   └── Web/            REST 接口 + 安全中心网页
│   └── ChatTop.Client/     WPF 客户端
│       ├── Services/       配置、本地存储、API、WebSocket、会话
│       ├── Models/         界面模型与本地文件结构
│       ├── Themes/         蓝白扁平样式
│       └── Windows/        登录 / 注册 / 主窗 / 聊天 / 设置 / 资料卡
├── deploy/                 supabase_schema.sql、render.yaml
├── scripts/                build-exe.ps1/.sh、run-server.sh
├── Dockerfile
└── .github/workflows/      自动打包 EXE 的 CI
```

## 本机跑起来（3 分钟）

需要 .NET 8 SDK。

```bash
# 1) 启动服务端（DEV 模式：内存存储，验证码打印在控制台）
./scripts/run-server.sh

# 2) 另开一个终端跑客户端（Windows 上）
dotnet run --project src/ChatTop.Client
```

客户端登录页点「服务器设置」填 `http://127.0.0.1:5000`。注册时验证码会打印在服务端终端里：

```
[DEV] 未配置 EmailJS，验证码只打到服务端日志：收件人 xxx，验证码 123456
```

> 内存存储重启即清空，只用于调试。要多人公网使用，必须接 Supabase，见下。

## 部署到公网（全部免费、不绑卡）

### 1. Supabase 建账号库

1. 注册 [Supabase](https://supabase.com)，新建一个免费项目
2. 打开 **SQL Editor**，整段执行 `deploy/supabase_schema.sql`
3. **Project Settings → API** 记下 `Project URL` 与 `service_role` key

### 2. EmailJS 接发信邮箱

1. 准备一个能正常收发的免费 Outlook 邮箱（发信邮箱，全局一个）
2. 注册 [EmailJS](https://www.emailjs.com) 免费账号 → **Email Services → Add New Service → Outlook 365 → Connect account**，记下 **Service ID**
3. 建一个通用模板（免费档上限 2 个），模板正文里放变量：

```
{{title}}

{{message}}

验证码：{{code}}（{{expiry_minutes}} 分钟内有效）

若不是本人操作，请打开 {{action_url}} 冻结账号。
```

   标题用 `{{subject}}`，收件人用 `{{to_email}}`。记下 **Template ID**
4. **Account → General** 取 **Public Key**；**Account → Security** 打开 *Allow EmailJS API for non-browser applications*，取 **Private Key**

### 3. Render 部署服务端

1. 把本仓库推到 GitHub，登录 [Render](https://render.com) → **New → Blueprint**，选这个仓库（会自动读 `deploy/render.yaml`）
   也可以 **New → Web Service** 直接选 Docker，Root Directory 留空
2. 在 Environment 里填：

| 变量 | 值 |
|---|---|
| `CHATTOP_SECRET` | 自动生成或自己填一串长随机字符 |
| `PUBLIC_BASE_URL` | 部署后的网址，如 `https://chattop-xxxx.onrender.com` |
| `SUPABASE_URL` | `https://xxxx.supabase.co` |
| `SUPABASE_SERVICE_KEY` | Supabase 的 service_role key |
| `EMAILJS_SERVICE_ID` / `EMAILJS_TEMPLATE_ID` / `EMAILJS_PUBLIC_KEY` / `EMAILJS_PRIVATE_KEY` | 上一步的四个值 |

3. 部署完访问 `https://你的域名/api/health`，应返回 `{"ok":true,"db":"supabase","mail":"emailjs"}`

### 4. 客户端连公网

打包好的 `ChatTop.exe` 打开 → 登录页「服务器设置」填 `https://你的域名` → 保存并测试 → 注册账号。

## 打包 EXE

Windows 本机：

```powershell
.\scripts\build-exe.ps1
```

Linux/macOS 交叉编译（要求 .NET 8 SDK）：

```bash
./scripts/build-exe.sh
```

产物：

- `publish/win-x64/ChatTop.exe`：自包含单文件，约 150 MB，**目标机器不用装 .NET**
- `publish/win-x64-framework/ChatTop.exe`：约 1 MB，需要装 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)

推送到 GitHub 后，Actions 的 `build-exe` 也会自动产出两个 EXE 作为 artifact。

## 账号安全设计

```
注册：userId + 昵称 + 邮箱 + 密码 → PBKDF2 加盐哈希入库 → 邮箱验证码激活 → 下发 8 枚一次性恢复码
登录：服务端校验密码 → 新设备/换 IP 触发邮箱验证码 → 签发 HMAC token（含 token 版本号）
连接：wss?token=… → 验签 + 查 status + 比对 token 版本 → 才进在线表
冻结：紧急冻结区填 userId 即冻结 → token 版本 +1、在线连接踢掉、拒绝登录
解冻：邮箱验证码 + 一次性恢复码 + 强制新密码 → 才回 active，旧 token 全失效
```

- **冻结容易、解冻难**：冻结不需要登录，解冻要双因子 + 改密，所以恶意者最多把你冻住，拿不到使用权
- **换绑邮箱**：本人区（本身已用旧邮箱验证码进入）+ 新邮箱验证码 + 恢复码
- 恢复码只存哈希，明文只在注册成功时显示一次，不经过邮箱

## 配置项（服务端环境变量）

| 变量 | 默认 | 说明 |
|---|---|---|
| `PORT` | 5000 | 监听端口，Render 会自动注入 |
| `CHATTOP_SECRET` | dev 值 | token / 验证码 / 恢复码的 HMAC 密钥，**公网必须换** |
| `PUBLIC_BASE_URL` | 空 | 邮件里安全中心链接用 |
| `SUPABASE_URL` / `SUPABASE_SERVICE_KEY` | 空 | 不填则用内存存储（重启丢账号） |
| `EMAILJS_*` | 空 | 不填则验证码发不出 |
| `CODE_MINUTES` | 10 | 验证码有效期 |
| `TOKEN_HOURS` | 168 | 连接 token 有效期 |
| `CHATTOP_DEV` | 0 | `1` 时未配邮件也把验证码打进日志、用于本机调试 |

## 已知限制（方案里已经写明的代价）

- **EmailJS 免费档 200 封/月**：注册、改密、跨设备登录、冻结告警都算，是整个账号体系的容量天花板
- **Render 免费档 15 分钟无流量休眠**，冷启动 20~60 秒，客户端会自动重连并显示「连接中…」
- 服务端**不存消息**：对方不在线时消息就丢了（只有自动回复这一句即时回执）
- 好友申请 / 群邀请同样不落库，对方离线就丢，需要重发
- 群成员名单各人本地一份，没有服务端权威校验
- 冻结/注销只动云端账号表，本地聊天记录不受影响
- 免费邮件可能进垃圾箱，建议把发信地址加白名单

## 与原始方案的两处工程取舍

1. **数据库访问走 Supabase PostgREST（HTTP）而不是 Npgsql**：维持"零 NuGet 包"的硬约束，代价是每张表只把可变字段放 `data jsonb`，另留少量真实列做查询索引。
2. **通讯录会话文件按 ID 命名**：方案里写的是 `好友A.json`，实现用 `u_alice.json` / `g_群ID.json`，避免改名后文件对不上；界面照旧显示备注名。

## 许可

MIT
