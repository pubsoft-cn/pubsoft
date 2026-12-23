---
purpose: PubSoft.Scheduling.Http 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Scheduling.Http

[English](README.md) | **简体中文**

`PubSoft.Scheduling` job 的 HTTP 执行器——无 ASP.NET Core 依赖。

## 注册

```csharp
services.AddPubSoftHttpExecutors();
// 然后配置 job：ExecutorType 为 "Http.Probe" 或 "Http.Resilient"
```

## 执行器

| 执行器 | 行为 | 用于 |
|---|---|---|
| `Http.Probe` | 单次请求；校验 URL/header/timeout + 预期状态码；绝不重试 | 健康/存活检查 |
| `Http.Resilient` | `PubSoft.Resilience` 重试/熔断策略；异步 token 获取访问需认证目标 | 调内部 HTTP 端点 |

`Http.Resilient` 默认只重试无 body 的 `GET`/`HEAD`/`OPTIONS`/`TRACE`；其他方法或带 content 请求须宿主显式 `AllowUnsafeRetries = true`，前提是已确认端点幂等。token、URL、凭据不进日志；错误面已脱敏。

熔断器按 host 分键、跨作业共享，因此只记录宿主健康证据：transport 失败与超时计为失败，HTTP 5xx、408、429 同计；任何 2xx 计为成功——即使不是作业预期的状态码，因为宿主确实处理了请求。客户端错误状态（3xx/4xx）与从未触达宿主的客户端校验失败（出口管控拦截、非法 header、token 不可用）双向不计——偶发 404 的轮询作业不会打开熔断阻断同 host 的无关作业，穿插的客户端错误也无法重置进行中的失败计数。取消归因只看令牌状态不看时钟：作业截止令牌已触发即按超时归因（计为宿主失败），不论调用方取消是否也已触发；只有截止令牌未触发而调用方令牌触发时才按调用方取消传播。

## 出口管控（SSRF）

任务 URL 受约束，低信任的任务写入方无法把调度器引向内网或云元数据端点：

- `HttpExecutorOptions.BlockPrivateNetworks`（默认 **true**）——拒绝解析到非公网
  地址的目标（RFC1918、loopback、link-local 含云元数据 `169.254.x.x`、CGNAT、组播、
  保留/过渡段，含 well-known NAT64 `64:ff9b::/96`）。检查在**连接时**执行：`ConnectCallback` 自行解析并固定地址，
  关闭了"校验到连接之间换 DNS 答案"的 rebinding 窗口。
- `HttpExecutorOptions.AllowedHosts`（默认空 = 不设白名单）——精确主机
  （`api.example.com`）或后缀通配（`.example.com` / `*.example.com`）。
  需要严格出口隔离时配置。
- `HttpExecutorOptions.FollowRedirects`（默认 **false**）——开启后由执行器手工
  跟随跳转（上限 8 跳）：每跳重新走 scheme/白名单/私网校验，跨主机时剥除
  `TokenRef` 与配置请求头。跨 origin 的跳转若会重发非空请求 body 则 fail-closed；
  301/302 的 `POST` 与 303 的方法降级为 `GET` 后可继续，但不带 body。
- `HttpExecutorOptions.UseSystemProxy`（默认 **false**）——环境/系统代理会绕过
  连接时检查，默认直连；options 校验**拒绝** `UseSystemProxy` 与
  `BlockPrivateNetworks` 同开的组合。

仅当任务确需探测宿主自身内网（如内网健康检查）时才将 `BlockPrivateNetworks` 置 false。

## 边界

job 注册、bitmask 排程、引擎上限与 state store 在 [PubSoft.Scheduling](../../platform/PubSoft.Scheduling/README.zh-CN.md)。本包只加执行器。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `HttpExecutorServiceCollectionExtensions`
- `PubSoft.Scheduling.Http`: `HttpExecutorConfig` `HttpExecutorOptions` `ProbeExecutor` `ResilientExecutor` `TokenRef`
重定向逐跳手工跟随并重复目标校验。当跳转改变 origin（scheme/host/port）时，任务配置请求头与 token 头不再转发——凭证绝不跨源发送。若跨源跳转会重发非空 request body，则直接失败，不向新 origin 发送。

