---
purpose: PubSoft.Authentication.OAuthProviders 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Authentication.OAuthProviders

[English](README.md) | **简体中文**

OAuth 渠道 provider 适配器（命名空间 `PubSoft.Authentication.OAuthProviders`）——各厂商登录流程的统一契约。

## Provider 一览

| 区域 | Provider |
|---|---|
| 国内 | 微信（H5/小程序/开放平台扫码、`getuserphonenumber`）、支付宝（RSA2 网关签名+验签）、企业微信、钉钉（HmacSHA256）、QQ、Gitee、百度、微博、抖音、今日头条、淘宝、华为、小米 |
| 国际 | Apple、Microsoft、Google、GitHub、GitLab、Twitter |

## 契约

```csharp
public interface IOAuthProvider
{
    string Provider { get; }
    bool SupportsChannelType(string channelType);
    Task<OAuthAuthorizeUrlResult> GetAuthorizeUrlAsync(OAuthAuthorizeUrlRequest request, CancellationToken ct = default);
    Task<OAuthCodeExchangeResult> ExchangeCodeAsync(string appId, string code, string? channelType = null, CancellationToken ct = default);
    Task<OAuthUserInfoResult> GetUserInfoAsync(string appId, string accessToken, CancellationToken ct = default);
    Task<OAuthPhoneResult> GetPhoneNumberAsync(string appId, string code, CancellationToken ct = default);
}
```

`IOAuthProviderRegistry.GetProvider(provider)` 按 provider 名称选择已注册的 provider 实例。

## 注册

```csharp
services.AddPubSoftOAuthProviders<MyChannelConfigProvider>();
```

- `IOAuthChannelConfigProvider` 由宿主实现——渠道凭证（`OAuthChannelConfig`：AppId/AppSecret/RedirectUri/`ExtraJson`）来自你的存储，库不自行读配置中的密钥
- 每个 provider 获得 `PubSoft.Resilience.Http` 策略下的 typed `HttpClient`（总/单次超时、重试、熔断）
- 支付宝渠道用 `ExtraJson` 中的 RSA2 密钥而非 AppSecret——provider 据此校验；畸形 `sign` 值 fail closed
- Twitter `code_challenge` 为显式参数（`OAuthAuthorizeUrlRequest.CodeChallenge`）

## 边界

provider 只返回原始厂商身份数据——用户创建、账号绑定、会话/JWT 签发、relay state 机与登录端点均为宿主编排。微信/企业微信 access token cache 为进程级共享，但对 distinct app 有固定容量；达到容量后取 token 仍成功，只是新 app key 不写入缓存。库自有日志与异常消息不写密钥。兼容 Native AOT。
授权 URL 对所有查询值（`app_id`/`state`/`scope`/`redirect_uri`）逐项编码。Provider 响应体按实际字节数限制 1 MiB——多字节 UTF-8 载荷无法绕过限制。generic provider 的 code exchange 与 user-info 在 provider 未返回非空 `OpenId` 时 fail closed——仅有 access token 不是身份证据。非 2xx 的 provider JSON 响应是 transport/protocol failure，绝不会被当作身份载荷解析。


## 凭据传输边界

typed provider client 会移除标准 `IHttpClientFactory` 日志管道（`RemoveAllLoggers()`），provider 自有日志只使用 ID、状态与耗时，不写凭据。这不消灭传输事实：反向代理、自定义 handler、APM 的完整 URL tag 或网络抓包仍能观测 query string。当前传输形态：

| 传输形态 | Provider/流程 |
|---|---|
| client secret 在 query | 微信全局 access token 与 code exchange 端点；企业微信 `gettoken` |
| 用户 access token 在 query | 微信 userinfo/手机号端点；企业微信 `getuserinfo`；抖音/华为/小米 userinfo；未覆盖传输方式的 `GenericOAuthProvider` 默认 userinfo（QQ/Gitee/百度/微博/Apple/头条） |
| client secret 在 POST form | `GenericOAuthProvider` token exchange；支付宝签名网关 form |
| userinfo 走 Bearer header | GitHub/GitLab/Google/Microsoft/Twitter |

启用 query 承载流程时，完整 URI 日志、代理 access log、APM URL tag 与自定义 `HttpMessageHandler` 管道都必须视为涉密宿主责任边界。

