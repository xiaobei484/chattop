# chattop

一个仿经典 QQ 9.0 风格的轻量聊天软件。客户端是 Windows 桌面程序（WPF，瘦长面板），服务端是一个只管转发的小服务。

**聊天记录、通讯录、群关系全部只存在你自己电脑上**（JSON 文件），服务器只存账号和安全事件——所以即使服务器挂了，本地历史一页也不会丢。

> 全程零第三方 NuGet 包：不装数据库驱动、不装聊天框架，只用 .NET 自带的能力。

---

## 一、一分钟看懂结构

```
chattop/
├─ src/ChatTop.Client/    Windows 客户端（WPF，瘦长 340x672）
├─ src/ChatTop.Server/    转发服务（ASP.NET Core Minimal API + WebSocket）
├─ src/ChatTop.Shared/    两端共用的消息协议
├─ deploy/                Render 部署描述 + Supabase 建表 SQL
├─ scripts/               一键打包 EXE / 本地启动服务
└─ .github/workflows/     推代码就自动构 EXE 的 CI
```

三块基础设施（全部免费档）：

| 用途 | 服务 | 免费额度 |
| --- | --- | --- |
| 服务端跑在 | Render Web Service | 750 小时/月，自带 HTTPS 与 WebSocket |
| 账号库 | Supabase Postgres | 500MB，永久免费 |
| 验证码邮件 | EmailJS | 200 封/月 |

---

## 二、跑起来（三步）

### 1. 建账号库

1. 注册 [Supabase](https://supabase.com)，新建一个项目（Region 选 Singapore）
2. 进入 **SQL Editor**，把 `deploy/supabase_schema.sql` 全文粘进去执行
3. 在 **Project Settings → API** 里抄下两个值：`Project URL`、`service_role` key（注意不是 anon key）

### 2. 发验证码的邮箱

1. 注册 [EmailJS](https://www.emailjs.com)，在 **Email Services** 里添加你自己的邮箱（Outlook 最省事，按它的授权流程点几下即可）
2. 在 **Email Templates** 新建一个模板，正文里用这些变量：

```
收件人：{{to_email}}
标题：{{subject}}
正文：{{title}}\n{{message}}\n验证码：{{code}}\n{{expiry_minutes}} 分钟内有效\n链接：{{action_url}}
```

3. 在 **Account → General** 里把 “Allow EmailJS API for non-browser applications” 打开
4. 抄下 `Service ID`、`Template ID`、`Public Key`、`Private Key`

### 3. 上 Render

1. 用 GitHub 登录 [Render](https://render.com)，**New → Blueprint**，选本仓库（会自动读 `deploy/render.yaml`）
2. 把上面抄到的 7 个值填进环境变量：`SUPABASE_URL`、`SUPABASE_SERVICE_KEY`、`EMAILJS_*` 四个、`PUBLIC_BASE_URL`（填部署后的域名，如 `https://chattop.onrender.com`）
3. 部署完访问 `/api/health`，看到 `{"ok":true,"db":"supabase","mail":"emailjs"}` 就是通了

> 免费档 15 分钟没人访问会休眠，下次打开要等 30 秒左右冷启动。这是免费方案唯一的硬伤。

---

## 三、客户端

### 自己编译

需要 .NET 8 SDK。

```bash
# Windows
dotnet build chattop.sln -c Release

# 打包成单文件 EXE（发给别人用这个）
scripts/build-exe.ps1        # Windows
scripts/build-exe.sh         # Linux / macOS 交叉编译
```

产物在 `publish/win-x64/ChatTop.exe`（自包含，约 60MB，对方不用装任何运行库）。

### 从 GitHub 直接下载

推代码后 CI 会自动构建，去 **Actions → build-exe → 最新一次运行** 页面底部下载 `chattop-win64-self-contained`。

### 首次使用

1. 打开程序 → 左下「设置」→ 把服务器地址填成你 Render 的域名
2. 注册：邮箱 → 收验证码 → 设昵称密码 → **抄下 8 个恢复码**（丢了就只能重新注册）
3. 登录后把 ID 告诉朋友，对方「联系人 → 加好友」里搜索即可

---

## 四、它到底安全在哪

- 密码：PBKDF2-SHA256 迭代 12 万次，库里只有哈希和盐
- 登录票据：HMAC 签名，带版本号；改密/冻结/踢下线会让旧票据当场失效
- 新设备登录：除了密码，还要邮箱验证码（二步验证）
- 紧急冻结：任何人都能用一个链接把账号冻上（防止手滑给骗子验证码），
  冻结后不自动解除，必须“邮箱验证码 + 一次性恢复码 + 强制改密”三件齐全才能恢复
- 恢复码：8 枚，用一枚少一枚，哈希存的，服务器也看不到原文
- 安全中心：浏览器打开 `https://你的域名/security`，三个页签：紧急冻结 / 登录本人区 / 解冻

---

## 五、接口一览

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| POST | `/api/register/start` | 发注册验证码 |
| POST | `/api/register/verify` | 校验验证码并建号，返回恢复码 |
| POST | `/api/login` | 密码登录（新设备返回 needCode） |
| POST | `/api/login/verify` | 新设备二步验证 |
| POST | `/api/password/forgot/start` / `verify` | 忘记密码 |
| GET | `/api/profile` | 我的资料 |
| POST | `/api/account/signature` / `autoreply` / `kick` | 签名 / 自动回复 / 踢下线 |
| POST | `/api/security/freeze` | 一键紧急冻结 |
| POST | `/api/security/unfreeze/start` / `verify` | 解冻（验证码 + 恢复码 + 新密码） |
| GET | `/api/security/me/overview` / `/api/security/devices` | 安全中心数据 |
| GET | `/api/health` | 健康检查 |
| WS | `/ws?token=` | 长连接：收发消息、在线状态 |

---

## 六、实现上的两个取舍

**1. 数据库不用 Npgsql，走 Supabase 的 PostgREST**
因为“零 NuGet”是硬约束。每张表只给几个真正需要查询的列（`user_id`、`email`、`status`…），
其余字段全部塞进一个 `data jsonb`，查改都走 HTTP + REST，跟发请求一样简单。
代价是没法事务，所以“改密 + 作废恢复码”这类操作靠先写后校的顺序保证幂等。

**2. 聊天文件按 ID 命名，不按名字**
推荐的 `好友A.json` 方案有个致命问题：好友改名后文件名就对不上了，还可能撞名。
所以实际存的是 `u_<对方ID>.json` 和 `g_<群ID>.json`，名字只存在文件内部。
好在导出备份时会保留 `chattop_data/` 这层目录，想手动翻也能看明白。

---

## 七、已知限制

- 服务端免费档会休眠，首消息可能要等 30 秒
- 群聊消息不做离线补发，离线期间的消息只存在发件人本地
- 客户端只能跑 Windows（WPF 的锅），Linux/macOS 只能编译不能跑
- 没有实现图片/文件发送，只有文字

---

## License

MIT
