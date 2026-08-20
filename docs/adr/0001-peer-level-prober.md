# Peer-Level Prober with Bidirectional Sync

Lemonkuma Prober's repo description ("数据缓存与查询服务") reads as a passive cache sitting in front of DivingFish and Lxns, which invites the assumption that it's a read-through proxy. We're instead building it as a third Prober, peer to DivingFish and Lxns rather than layered in front of them: it holds its own persistent copy of player data and syncs bidirectionally (pull and push, both user-triggered and optionally scheduled) with both services, so it can act as an authoritative data source in its own right — not just a cache.

## Considered alternative

A stateless aggregator that transforms each request into a live call to DivingFish/Lxns and never persists data was rejected — it would satisfy the "query" half of the repo description but not the "cache" half, and it can't support push-to-source sync since there'd be nothing local to push.
