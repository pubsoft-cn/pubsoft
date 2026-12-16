# 运维语义 — 生产运行纪律

> 库不负责调度你的生活：retention/归档/清理是**宿主显式调用的原语**，不挂调度就永远不发生。

## 健康检查必须说实话

任何带状态报告的组件接 readiness：
- 密钥池 `Degraded` → unhealthy（**宿主责任**：内置 health 端点对 Degraded 仍返 200——
  关键依赖的 Degraded 必须由宿主转写进 readiness 聚合为 unhealthy，不能依赖默认映射）
- 分布式存储（Redis/DB）连通性 → 按依赖深度接入
- **功能降级但健康检查全绿 = 事故放大镜**——流量继续打进半死实例

## 限流件与探针的循环依赖

限流若用 Redis/集群配额：**探针路径必须豁免或独立高配额**——否则 Redis 故障时
`/health` 在到达健康聚合器之前就被限流件 500 截断，丢失明确 Unhealthy 语义只剩"非 200"，
排障面直接糊掉。前提是该路径有边界保护（LB/私网限定）——裸奔豁免等于开 DoS 后门。

## 审计生命周期

1. **retention/归档/清理显式调度**——用 `PubSoft.Scheduling` fenced worker 或等价物挂定期作业
2. **export-before-delete**：归档导出先于物理删除；同上下文时归档+删除原子提交，跨存储 at-least-once——对账作业按此设计
3. 审计查询走 `IgnoreQueryFilters` 须显式——软删隐藏是过滤器语义不是数据消失

## Outbox 幂等是业务责任

at-least-once 意味着**重复投递必然发生**（重启/重平衡/重试）。消费 handler 必须幂等：
- 天然幂等键优先（业务唯一约束）
- 其次消费端去重表
- 不变量测试：同一消息连投两次 → 副作用恰好一次

## 租户上下文变更的层级法则

`AsyncLocal` 的 `Change()` **不回流调用帧**——在包裹 `await next()` 的层（中间件/endpoint filter）
做租户/member 范围变更才生效。在普通 filter/服务方法里改等于没改——且**测试不一定会抓到**，
因为单测上下文 often 已经在 scope 内。这是跨租户读取事故的头号温床。

## 限流与边界的部署前提

只部署在**剥除外部 X-Forwarded-For** 的网关/LB 之后——启用限流时框架清空 `KnownProxies`，
无受信边缘意味着 IP 键全部可伪造，限流/审计两条线同时失效。

## 密钥卫生红线

- `appsettings.json` 只放 `dev-*-change-me` 默认值；生产密钥一律 env/secret 管理
- 密钥入库扫描进 CI——无例外路径
- `AesEncryptor` 输入必须高熵密钥材料（见 security-posture.md）
