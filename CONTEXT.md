# Lemonkuma Prober

舞萌DX（maimai DX）玩家数据缓存与查询服务。与水鱼查分器（DivingFish）、落雪咖啡屋（Lxns）互为同级的第三个 Prober，支持与二者双向拉取/推送玩家数据，而不只是在外面包一层聚合缓存。

## Language

**Prober（查分器）**:
帮玩家管理、同步、展示 maimai DX 游玩记录的服务。DivingFish、Lxns、以及本服务（Lemonkuma Prober）三者互为同级的 Prober——彼此不隶属，都可以作为玩家数据的权威来源，并支持互相同步（拉取/推送）。
_Avoid_: 把 Lemonkuma Prober 说成是"包在 DivingFish/Lxns 外面的一层"；三者是平级关系。

**Common 模型**:
DivingFish、Lxns、Lemonkuma Prober 三者各自数据格式的统一领域表示（玩家、成绩、曲目等）。各数据源的原始模型转换为 Common 类型后才在 Prober 内部使用或对外提供。
_Avoid_: 直接用某一个数据源的原始模型代表玩家数据的通用概念。

**第三方应用（App）**:
经玩家授权、以 OAuth 代表其访问 Lemonkuma 数据的独立程序，有独立身份、登记的回调地址与 scope，可被玩家单独撤销。
_Avoid_: 用「API Key」指代应用身份；把访问范围说成权限。

**授权（Authorization）**:
玩家对某个第三方应用、在某一组 scope 上的同意记录；可撤销，撤销后该应用换出的令牌随之失效。应用侧的用户标识（`ref:`）挂在授权上。
_Avoid_: 把授权说成令牌；把授权说成 scope 列表本身。

**授权码 / 设备码**:
用户同意后发给应用的一次性短时凭证，用于换令牌；授权码 60 秒且绑定 PKCE，设备码给没有浏览器的消费者轮询。
_Avoid_: 把授权码直接叫令牌。

**on-behalf-of**:
机密应用凭一份用户标识（`sub:` / `ref:` / `username:`）直接为某个已授权用户换 5 分钟令牌的 grant，用于 bot 的后台任务；查不到人与未授权都返回 `consent_required`。
_Avoid_: 说成模拟登录；把它当设备码用。

**配额（Quota）**:
按 UTC 日与小时窗计的调用限额（每用户/每应用），数据调用超限回 429，换票超限回 `slow_down`；同一分钟内的重复请求不重复计。
_Avoid_: 与 Personal Token 的用户级速率限制混用。

**MCP 工具**:
`/mcp`（Streamable HTTP）上按 scope 声明的工具面；用户永远由令牌决定，公开工具也要求已授权登录。
_Avoid_: 把工具参数里的 userId 当身份来源。

**Personal Token（个人令牌）**:
玩家只代表自己访问自己数据的凭据，用于自部署工具与导入脚本，可轮换、可撤销，不代表第三方应用。
_Avoid_: 与第三方应用的授权混用；跟随水鱼叫成 `Import-Token`。

**上游绑定（Link）**:
一个玩家对 DivingFish 或 Lxns 的一条 OAuth 授权关系，记录上游账号标识、已获 scope 与状态；是同步任务可执行的前提。Lxns 的 refresh token 加密存库，轮换后写回并由内存缓存最新值。
_Avoid_: 把绑定说成配置；把解绑说成注销。

**待处理绑定（Pending binding）**:
开始绑定到回调/首次轮询完成之间的临时会话，含 state 或 device code、PKCE verifier 与 nonce，加密落库、15 分钟过期，回调或轮询消费。
_Avoid_: 与绑定本身混同；把 device code 当长期凭据。

**快照（Snapshot）**:
某玩家在某一时刻从一条活跃上游绑定拉回的资料与全量成绩集合；一次成功同步整体替换旧快照，失败保留旧快照并记录错误。`PlayerProfile.Provider` 记下这份快照的来源上游。
_Avoid_: 把单条成绩行当快照；把上游实时响应当成已落库数据。

**同步（Sync）**:
按活跃绑定拉取上游快照并写入本地。10 秒内的重复触发合并为一次拉取；资料超过 10 分钟自动刷新，全量成绩只在显式触发（MCP `trigger_sync`）时拉取。
_Avoid_: 与向上游推送成绩混用。

**UPSTREAM_ERROR**:
同步失败时写在快照上的依据码，快照内容保持上一次成功的值。401 重试后仍失败把绑定标为 `NeedsReexchange`，权限类失败标为 `NeedsPermission`。超时与 5xx 走一次重试，仍失败同样落这个码；429 不重试。
_Avoid_: 把上游失败当成快照失效或删除快照。

**上游超时（Upstream timeout）**:
数据面上游请求 3 秒上限（`Providers:RequestTimeoutSeconds`），超时与 5xx、传输错误一样只重试一次，调用方取消不重试。
_Avoid_: 与 token 刷新那次 401 重试混为一谈。

**请求 ID（request_id）**:
每个数据面响应带上的关联标识，同时出现在 `X-Request-Id` 与日志里；调用方送来的同名头会被沿用。
_Avoid_: 把它当认证凭据。

**掩码（MASKED）**:
跨用户查看时服务端的可见性决定：看他人一律 `may_masked=true`；目标上游权限失效（`NeedsPermission`）时返回 `MASKED` 而不给半份数据，看自己不受影响。
_Avoid_: 与 bot 本地的 `allow_other` 开关混同；把掩码说成 404。

**个人密钥导入（PersonalKey）**:
迁移期能力：bot 用应用身份为已绑定 `ref:` 的用户提交存量 Lxns 个人密钥，验证后加密存成 `CredentialKind=PersonalKey` 的链接，请求时以 `X-User-Token` 发送；不会覆盖有效 OAuth 链接。
_Avoid_: 当成长期的第二种授权方式；与 `lpt_` Personal Token 混用。

**应用控制台（Console）**:
登录用户管理自己应用的界面（前端仓 `/console`，后端 `/api/apps` JSON API）：登记、改 scope/回调、重建 secret（只显示一次）、删除并撤销授权。只读 scope 自动通过。
_Avoid_: 当成玩家个人设置页；把 HTML 再写回后端。

**审核（Review）**:
含 `records.write` 或 `sync.trigger` 的应用停在 `Pending`，由 `OAuth:AdminUsers` 里的人在控制台通过或拒绝；审核通过前授权页拿不到写 scope。
_Avoid_: 与玩家对应用的授权同意混为一谈。
