# VelaShell 统一认证服务(velashell-identity)

VelaShell 生态的 **OIDC 授权服务器**(OpenIddict + MongoDB)。账号、登录、注册、改口令都在这里,
下游服务只验令牌、不碰口令。

```
浏览器                     统一认证 (7020)              下游服务(市场 / 资讯 / …)
  │  点"登录"                    │                            │
  ├──── /connect/authorize ─────▶│                            │
  │                              │ 没登录 → 登录页/注册页        │
  │◀──── 302 回 /callback?code ──┤                            │
  ├──── /connect/token ─────────▶│                            │
  │◀──── access_token(JWT) ─────┤                            │
  ├──── Authorization: Bearer ───┼───────────────────────────▶│
  │                              │◀── 拉 JWKS 验签(仅第一次)──┤
```

> **2026-08-30 从 [velashell-markets](https://github.com/VelaShell/velashell-markets) 拆出。**
> 拆分的理由是它已经不只服务插件市场了:资讯服务在用,以后还会有别的。
> 一个信任根不该跟着某个业务仓库的发版节奏走。

## 跑起来

```powershell
cp .env.example .env                  # 至少改掉 MONGO_ROOT_PASSWORD
pwsh ./build/Publish-Image.ps1        # 出镜像 velashell/identity:latest
docker compose up -d
```

**本仓库没有 Dockerfile** —— 镜像由 .NET SDK 的容器发布直接产出
(`dotnet publish -t:PublishContainer`),compose 只负责跑,不负责造。
所以改了代码之后要**先重跑一遍发布脚本**,`docker compose up -d` 不会替你重新构建。

镜像的名字、标签、基础镜像、非 root 用户与暴露端口全写在
`src/VelaShell.Identity/VelaShell.Identity.csproj` 的「容器」段里,只有那一处。

本仓库的 compose **自带一个 MongoDB**,所以它能独立跑起来 —— 开发认证服务不必先起一整套业务系统。
生产上把 `MONGO_CONNECTION` 指向共享副本集即可(库名仍是 `velashell-identity`)。

搬到别的机器上部署:

```powershell
pwsh ./build/Publish-Image.ps1 -Archive   # build/velashell-identity.tar.gz
```

目标机上 `docker load -i velashell-identity.tar.gz` 再 `docker compose up -d`。
只出包、不碰本机镜像库的话加 `-SkipLocal`,那条路连 Docker 守护进程都不需要。

推自建仓库(Harbor 等):

```powershell
docker login harbor.easilynet.top
pwsh ./build/Publish-Image.ps1 -Push            # → harbor.easilynet.top/velashell/identity:latest
pwsh ./build/Publish-Image.ps1 -Push -Tag 2026-09-12   # 想并存多个版本时带标签
```

`-Registry` 默认就是 `harbor.easilynet.top`,推别处才需要传;**光有默认值不会推,
必须给 `-Push`** —— 否则日常的本机发布会顺手推一趟远端。

⚠️ 镜像名的第一段 `velashell` 是 **Harbor 上的项目名**:Harbor 只认已经建好的项目,
也不会自动创建,单段的名字(旧的 `velashell-identity`)会被直接拒。
Harbor 用自签证书的话,CA 要装进本机信任库 —— SDK 自己发 HTTPS 请求,
不认 Docker 守护进程那份 `insecure-registries`。

目标机上不重新构建,直接拉:在 `.env` 里写

```ini
IDENTITY_IMAGE=harbor.easilynet.top/velashell/identity:latest
```

然后 `docker compose pull && docker compose up -d`。compose 里两处 `image:` 用的是
同一个变量(`identity` 与 `identity-keys-init` 必须是同一个镜像),改一处就够。

⚠️ 这里**不要**用 `docker save` 导镜像:SDK 已经会直接写 tar.gz,
多绕一层还得先有个跑着的守护进程。

## ⚠️ SDK 容器发布的两个默认值

改回默认会静默出问题,动 csproj 的「容器」段之前先读这两条:

- **`LocalRegistry` 不能留空。** 留空是"自动探测本机容器运行时"。装了 WSL 容器支持的
  Windows 上它可能挑中 WSL 的容器存储(`wslc`)而不是 Docker Desktop ——
  发布报成功,但 `docker images` 里查无此人,compose 起不来。
- **`ContainerUser` 必须显式写。** 只要显式指定了 `ContainerBaseImage`,SDK 就认定
  "这不是微软的默认镜像",于是**不再自动设置非 root 用户** —— 不写就是 root 跑的。

还有一条连带的:SDK 容器发布**没有 `RUN`,也就没法 `chown`**。
`identity-keys` 这个命名卷首次挂载会被 Docker 建成 root 所有,非 root 的 `app` 写不进去,
签名密钥一条都落不下。compose 里因此有个 `identity-keys-init` 服务:
拿**同一个镜像**以 root 跑一次 `chown` 就退出,不额外引入别的镜像。

`ContainerBaseImage` 里的运行时**不能比编译用的 SDK 旧** —— 运行时只能向前滚补丁,
旧运行时跑新 SDK 编出来的程序集会直接"找不到框架"。换基础镜像前先
`docker run --rm <镜像> ls /usr/share/dotnet/shared/Microsoft.AspNetCore.App` 确认一眼。

```bash
dotnet build VelaShell.Identity.slnx
```

| 地址 | 是什么 |
| --- | --- |
| <http://localhost:7020> | 登录后首页会显示你的 `sub` |
| <http://localhost:7020/account/register> | 注册 |
| <http://localhost:7020/.well-known/openid-configuration> | discovery |

第一次进来没有任何账号,两条路选一条:打开注册页自助注册;或在 `.env` 里填
`BOOTSTRAP_USER` / `BOOTSTRAP_PASSWORD`,启动时会建好第一个账号,`sub` 打在启动日志里。

## ⚠️ 三个"改了就出事"的值

拆分时刻意保留了原值,别"顺手统一命名":

| 值 | 在哪 | 改了会怎样 |
| --- | --- | --- |
| `velashell-market-identity` | `Program.cs` 的 `SetApplicationName` | DataProtection 的密钥环隔离键。改了 = 换一套密钥,**所有人当场被登出**,正停在登录页的人还会拿到防伪校验失败 |
| `velashell-identity` | 连接串里的库名 | 账号所在地。改了 = **所有账号消失** |
| `Identity:Issuer` | compose / 配置 | 令牌里的 `iss`。改了 = **所有已发出的令牌立刻失效**,且每个下游服务的 `Auth__Issuer` 都要同步改 |

名字里那个 "market" 是历史包袱,不是笔误。

另外 `identity-keys` 卷里是签名与加密密钥,**丢了等于换签发者** —— 它要进备份清单。

## 接一个新服务进来

客户端与 scope **不需要手工写库**:本服务每次启动都按配置覆盖进 MongoDB,
于是"改配置 → 重启"是唯一的管理方式,不会出现配置与库不一致的第三种状态。

在 `docker-compose.yml` 里加两组环境变量(索引接着已有的往后排):

```yaml
# 新的 API 资源(scope)。它决定下游令牌里的 aud。
- Identity__Scopes__2__Name=velashell-newthing
- Identity__Scopes__2__Resources__0=velashell-newthing
# 新服务的客户端。回跳地址必须锁死在那个服务自己的域名上 —— 这是防钓鱼的第一道闸。
- Identity__Clients__2__ClientId=velashell-newthing-web
- Identity__Clients__2__DisplayName=某个新服务
- Identity__Clients__2__ClientSecret=${NEWTHING_CLIENT_SECRET}   # 有后端的机密客户端才填
- Identity__Clients__2__RedirectUris__0=https://newthing.example.com/signin-oidc
- Identity__Clients__2__PostLogoutRedirectUris__0=https://newthing.example.com/
- Identity__Clients__2__Scopes__0=velashell-newthing
```

**每个服务给自己一个独立的 scope,不要复用别人的。** 令牌不该跨服务通用 ——
市场用户的令牌不该能打到资讯服务上。

### 授权:本服务不管

**认证服务只回答"你是 `sub=xxx`"。"你能干什么"由每个下游服务自己判定。**

这不是偷懒,是有意的分层:市场的审核员、资讯服务的管理员,都是那些服务自己的概念。
把角色塞进认证服务,意味着每加一种权限就要动这个信任根 —— 而它是最不该频繁改动的东西。

下游的做法都一样:配一份 `sub` 白名单,空列表 = 谁都进不去(fail-closed)。
参考 `velashell-markets` 的 `Auth:ModeratorSubjects` 与 `velashell-feeds` 的 `Auth:AdminSubjects`。

### 开放注册与"只让管理员进"

本服务对所有人开放注册(`Accounts__AllowSelfRegistration`)。这**不影响**下游服务限制访问:
任何人都能注册、都能拿到令牌,但拿不到任何下游的准入 —— 那由白名单决定。

需要一个完全不对外的部署时,把 `ALLOW_SELF_REGISTRATION` 关掉(或在管理后台关掉),用 `BOOTSTRAP_USER` 建账号。

## 管理后台(`/admin`)

认证服务**自己的**运维入口:发信(SMTP)设置与测试信、注册与口令策略、防爆破参数,以及账号的停用 / 启用 / 解除锁定。

**谁是管理员只认配置**:`Admin__Subjects__0`(`.env` 的 `ADMIN_SUBJECT`),要多个就接着加 `__1`、`__2`。
空名单 = 谁都进不去(fail-closed);不在名单里的已登录账号访问 `/admin` 一律 404。
名单不进库、后台里也改不了 —— 一个能在后台把自己提成管理员的系统,等于没有这道闸。
这与"本服务不管授权"不冲突:它管的只是认证服务自身的运维,不进任何令牌,下游的权限照旧由下游自己的白名单决定。

**后台设置覆盖部署配置。** 三节(发信 / 注册与口令 / 防爆破)各自独立:

| 状态 | 生效值 |
| --- | --- |
| 从没在后台保存过(页面上标「部署配置」) | 环境变量 / appsettings |
| 在后台保存过(标「后台设置」) | 库里 `settings` 集合的那份,**整节**覆盖,保存即生效、不用重启 |
| 点了「恢复为部署配置」 | 回到环境变量 / appsettings |

⚠️ 所以一旦在后台保存过某一节,再改 `.env` 里对应的变量就**不起作用**了,要先在后台恢复。
多实例部署时,其它实例最多一分钟后跟上(定期回读)。

SMTP 口令经 DataProtection 加密后存库,页面上从不回显(口令框留空 = 不修改)。
它与 `identity-keys` 卷里的密钥环绑定 —— 卷丢了这份口令就解不开,日志会提示,到后台重填一次即可。

账号**不提供删除**:`_id` 就是 `sub`,下游的归属关系全指向它。要让一个人进不来,停用就够了 ——
停用会换掉安全戳,该账号所有设备上的会话立即失效,刷新令牌换不出新的访问令牌。不能停用自己。

`Accounts:Bootstrap` 与客户端 / scope 不在后台可改的范围:前者只在空库首次启动时用一次;
后者仍然只靠"改配置 → 重启"管理(见上文)。

## 协议这边定了什么

| 项 | 值 | 为什么 |
| --- | --- | --- |
| 流程 | 授权码 + **强制 PKCE** | 浏览器里的公开客户端没地方藏密钥,PKCE 是它唯一能证明"换码的人就是发起授权的人"的手段 |
| 关掉的流程 | 隐式、口令 | 隐式流会把令牌塞进地址栏;口令流让第三方页面直接碰到用户口令 |
| 同意页 | 不弹(`ConsentTypes.Implicit`) | 都是第一方应用。用户点了"登录"就是同意,再问一遍只是噪音 |
| 访问令牌 | **不加密**的 JWT,1 小时 | 下游是独立的资源服务器,要靠 JWKS 自行验签解析。OpenIddict 默认会加密,代码里显式关掉了 |
| 授权码/刷新令牌 | 加密,14 天 | 纯内部凭据,外面没有任何人需要读得懂 |

## issuer:唯一一个容易配错的地方

`Identity:Issuer` 同时是三样东西:令牌里 `iss` 的值、discovery 文档里所有端点 URL 的前缀
(**包括 `jwks_uri`**)、前端点"登录"时跳过去的地址。所以它必须是**浏览器打得开**的地址。

下游服务跑在容器里时,那里的 `localhost` 指的是它自己。于是下游侧分成两个配置:

| 配置 | 含义 |
| --- | --- |
| `Auth:Issuer` | 令牌里 `iss` 应该长什么样。校验用 |
| `Auth:Authority` | 下游实际能访问到的地址。拉 discovery 与 JWKS 用 |

> 令牌里的 `iss` 一定带结尾斜杠(`http://localhost:7020/`),因为 OpenIddict 用 `Uri` 表示 issuer。
> 配置里几乎没人会带。下游两种写法都要认 —— 只认一种的话,这个差别会精确地表现成
> "登录成功,但调任何接口都是 401"。

## 账号

存在 MongoDB 的 `accounts` 集合,口令用框架自带的 `PasswordHasher<T>`(PBKDF2)散列。
没有引入 ASP.NET Core Identity 那一整套 —— 它的价值在角色、双因素、外部登录等一批这里用不到的能力,
代价是一层要专门适配 MongoDB 的抽象。

**`_id` 就是 `sub`,一经签发不可更改**:市场那边的 `Plugin.OwnerSubject`、`Review.Subject`,
资讯服务的 `AdminSubjects`,存的都是它。换了 sub 等于换了个人。
用户名和邮箱都允许改,sub 不允许。

### 头像

账号中心可以上传头像(PNG / JPEG / WebP,≤ 1 MB,宽高 ≤ 4096)。浏览器端先居中裁成 256×256 再传,一张通常只有十几 KB。
类型一律按文件头判定,不信上传时报的 Content-Type;SVG 不收(它是能带脚本的文档)。
图存在 `avatars` 集合里,经 `GET /avatars/{sub}?v={版本}` **公开**提供(下游页面上看头像的人不一定登录过),
带对版本号时永久缓存,换图即换地址。

访问令牌与 userinfo 里带 OIDC 标准声明 `picture`(绝对地址,前缀是 Issuer),id_token 在申请了 `profile` 时带 —— 与 `name` 同一规则。
没传过头像就没有这条声明,下游自己回落到首字母。换头像后,已签出的令牌里仍是旧地址,直到下一次续期。

### 已接入的应用

账号中心列出的是**这个账号真正授权过**的应用(有有效授权记录或未过期令牌的那些),不是全部已登记的客户端。
「移除」吊销该账号对该应用的全部授权与令牌:应用下一次续期就会被要求重新登录。
应用本身的注册不受影响;已签出的访问令牌是下游自行验签的 JWT,切不掉,最长还能用一个访问令牌寿命。

### 防爆破与防撞库

两道闸,挡的是两种攻击:

| 机制 | 配置 | 挡什么 |
| --- | --- | --- |
| 账号锁定 | `Accounts__MaxFailedAttempts`(默认 8)、`Accounts__LockoutDuration`(默认 15 分钟) | 盯着**一个**账号反复猜口令 |
| 按来源 IP 限速 | `Accounts__FormPostsPerMinutePerIp`(默认 20,`0` = 不限) | 撞库:拿泄露的账号口令表,每个账号只试一两次,永远碰不到锁定阈值 |
| 人机验证(Cap 工作量证明) | `Captcha__Enabled`(默认开)、`Captcha__Difficulty`(默认 1,000,000),后台可调 | 让每一次登录 / 注册 / 找回口令的尝试都要付出算力,批量爆破的成本随次数线性上涨 |

限速只作用于账号表单的 POST(登录、注册、找回、重置、改口令),看页面不受影响;
超出的请求直接回 429,不进口令校验,也就不会顺带把别人的账号锁住。
来源 IP 取自 `X-Forwarded-For` —— 前提仍然是容器只暴露给反代(见上文 issuer 一节的部署约束)。

页面这边配套的几条:登录失败一律回"用户名或口令不正确",账号不存在时也跑一遍等价的散列校验,
响应时间不泄露用户名是否存在;"已停用"只在口令核对正确之后才会说;
输入框的占位文字只写"请输入用户名或邮箱"这类说明,**不放任何真实存在的用户名**。

### 人机验证(Cap)

登录、注册、找回口令三张表单上有一个 [Cap](https://trycap.dev) 验证组件:提交之前,浏览器要先在 Web Worker 里
算完一道 HashWX 工作量证明题。用户一开始动鼠标或敲键盘,组件就在后台预算,多数人点到它时已经算完了。
算出来的令牌随表单提交,服务端**核销一次即作废** —— 每次尝试都要重新付一遍算力。
核销排在口令校验之前:没付过算力的请求碰不到口令散列,也不会累加别人账号的失败计数。

它挡的是"每次尝试几乎零成本"的批量爆破;**不**识别老老实实跑真浏览器、愿意付算力的机器人,那一类靠限速与锁定兜着。
Cap 的浏览器环境检测(instrumentation)没有接:它要在服务端现场生成混淆过的 JS,只有 Node 上的 `capjs-core` 能做。

**全在本进程里,没有额外的服务。** 服务端是 `capjs-core` 0.1.20 中工作量证明部分的 C# 移植(`Captcha/`):

| 部分 | 怎么做 |
| --- | --- |
| 协议 | Cap format 2,与 `cap-widget` 0.1.64 对接:`POST /cap/challenge` 发题,`POST /cap/redeem` 兑换 |
| HashWX 校验 | 用 [Wasmtime](https://github.com/bytecodealliance/wasmtime-dotnet) 在进程内跑 `wwwroot/lib/cap/hashwx.wasm` —— 浏览器求解用的就是这同一个文件,两边逐位一致 |
| 质询令牌 | DataProtection 加密并带到期时间(对验证组件是不透明的,所以不复刻 capjs-core 的 JWT 格式) |
| 防重放 / 一次性令牌 | `captcha_challenges` 与 `captcha_tokens` 两个集合,唯一键 + TTL;库里只存令牌 secret 的 SHA-256 |
| 不支持 WebAssembly 的浏览器 | 组件带 `?wasm=0` 时改发 sha256-pow,组件有纯 JS 求解器(慢,但还能登录) |

组件脚本与两个 wasm 都放在 `wwwroot/lib/cap/`,**不走 jsDelivr** —— 登录页不该因为一个 CDN 挂了或在某些地区被墙就打不开。
⚠️ 升级时这几个文件要**一起换**,并且换成配套的版本:`cap.min.js`(npm `cap-widget`)、`hashwx.wasm` 与
`cap_wasm_bg.wasm`(npm `@cap.js/wasm`,版本见 `cap.min.js` 里的 `WASM_VERSION`)。服务端校验读的就是这里的 `hashwx.wasm`。

**`Captcha__Enabled` 是总闸**,与后台其它设置的规则不同:部署配置里关掉就是彻底关掉,后台开关盖不过它。
人机验证挂在登录页上,一旦它出了故障,管理员自己也登不进后台去关 —— 那时唯一的出路是改环境变量重启,这条路必须永远走得通。
总闸开着时,后台「防爆破」一节可以关掉它、调难度(保存即生效)。

两个端点各有一条按 IP 的限速(每分钟 60 次),关掉人机验证时它们一律 404。
