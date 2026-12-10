# PostgreSQL 落库，SQLite 只用于测试

授权、绑定与配额都靠唯一约束和事务：授权码一次性、refresh 轮换、`(user, app)` 与 `(user, provider)` 不重复、每日配额并发自增。这些在并发写下的正确性直接换来 PostgreSQL。生产与开发（docker compose）都用它，单套迁移。

SQLite 不被排除在运行时之外，但只作为**测试**库：内存连接 + `EnsureCreated()`，不起容器也能跑。代价是测试库由模型生成、不走迁移，所以需要一个对迁移的冒烟检查（`migrate` 后在 Postgres 上跑最小读写），防止模型与迁移漂移。

自部署因此需要 Docker 或本机 Postgres。这是为并发正确性接受的部署成本。

## Considered options

- **SQLite 作为唯一 provider**——部署最轻，但写串行化，配额与轮换在并发下要靠手写锁；先多一次迁移到 Postgres，不如直接用。
- **MySQL/MariaDB**——可用，但 JSON 与部分索引能力不如 Postgres，团队也无意多学一套。
- **SQL Server**——重，自部署镜像大。
- **EF InMemory**——不模拟约束与事务，只适合早先的纯单元测试，作测试库不如 SQLite。

## Consequences

- 本地与自部署要有 Postgres；README 与 compose 文件属于发布物。
- 两套 provider 的 SQL 方言差异被限制在迁移与少数列类型上，实体保持可移植。
- 测试库用 `EnsureCreated`，因此必须有迁移冒烟检查。
