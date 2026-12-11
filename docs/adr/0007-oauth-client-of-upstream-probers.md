# Lemonkuma as an OAuth Client of DivingFish and Lxns

拉取与推送都要以玩家在对方服务上的授权为前提，两家上游都已把第三方访问收敛到 OAuth，`Developer-Token` 与 Personal Key 正被取代。Lemonkuma 因此是这两家授权服务器的**客户端**：为每个玩家各存一条授权关系与一套令牌，与 Lemonkuma 自己的入站鉴权（ADR-0006）是两套独立的东西。

DivingFish 侧注册为机密客户端，只用 `on-behalf-of` 换 5 分钟票并在有效期内缓存；subject 用 `ref:sha256(client_id:external_id)`，`external_id` 取 Lemonkuma 自己的用户 ID，玩家经设备码绑定一次后建立映射。拿不到票时的 `consent_required` 是正常状态，不是错误：转成「请绑定水鱼账号」并出示设备码，绑定完成前该玩家的同步任务跳过。`subject=qq:` 的过渡写法不用。Lxns 侧走授权码 + PKCE，保存 30 天 refresh token，到期或撤销后走同一条重新授权路径。Lxns 每次刷新轮换出的新 refresh token 加密写回同一条链接，写入是比较并交换：旧刷新不会覆盖别处已存的新值；进程重启后从链接取回它继续刷新，内存里另存一份最新值供同一进程的 401 重试使用。绑定进行中的待处理会话（state 或 device code、PKCE verifier、nonce）同样加密落库、15 分钟过期，回调或轮询按 key 消费；重启或多实例都能接着走完。

授权关系落库为 `ProviderLink`（玩家、上游、上游账号标识、已获 scope、状态），令牌加密存盘、只在内存解密；解绑即撤销并删票。推送到上游需要写 scope，DivingFish 的人工审核与 Lxns 的 `allow_third_party_write_data` 都要提前申请，审核未过时只做拉取。上游的掩码（DivingFish `mask`）与第三方可见性开关（Lxns 的四个 `allow_third_party_*`）是数据语义的一部分，读到的就是掩码后的值，不能拿去覆盖未掩码的副本。

## Considered options

- **让玩家自己贴 Import-Token / Personal Key**——放弃：每次都要玩家操作且无法自动轮换，两家都在往 OAuth 退，贴出来的密钥权限也超出同步所需。
- **继续用 `Developer-Token` 直到 410 再改**——放弃：2027-01-01 的死线就在眼前，而当前还没上线，直接按新接口建比先建后迁省一遍。

## Consequences

- `consent_required`、`slow_down`、`invalid_token` 成为同步链路的一等状态，需要退避与重试策略，不能当异常抛。
- 每个玩家对每个上游都有一条可能失效的授权；同步的「可执行」判定要先查 `ProviderLink`。
- 令牌换取有小时配额，缓存与复用是正确性要求，不是优化。

## Addendum: importing existing Lxns personal keys (#17)

The bot already holds Lxns personal keys for a cohort of users, so re-running the browser flow for all of them is a one-off migration cost rather than the long-term shape. `POST /links/lxns/import` accepts `{external_id, personal_token}` from an app token bound to that `ref:`, verifies the key with one player read, and stores it encrypted on a `CredentialKind=PersonalKey` link whose subject is `key:<friend_code>`. Personal-key links have no refresh: the stored key is the token on every call, sent as `X-User-Token`, and a 401 moves the link to `NeedsReexchange` without a retry. A live OAuth link for the same user is never overwritten; re-importing a personal key replaces the stored key. OAuth stays the default, and both providers' sync sources branch on the credential kind.
