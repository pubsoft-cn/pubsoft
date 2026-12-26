---
purpose: package-level hosting guide for PubSoft.Authentication.OAuthProviders
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Authentication.OAuthProviders

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Authentication.OAuthProviders/README.zh-CN.md)

OAuth channel provider adapters (namespace `PubSoft.Authentication.OAuthProviders`) — a uniform contract over 19 vendor login flows.

## Providers

| Region | Providers |
|---|---|
| China | WeChat (H5/mini-program/open-platform, `getuserphonenumber`), Alipay (RSA2 gateway sign + verify), WeCom, DingTalk (HmacSHA256), QQ, Gitee, Baidu, Weibo, Douyin, Toutiao, Taobao, Huawei, Xiaomi |
| Global | Apple, Microsoft, Google, GitHub, GitLab, Twitter |

## Contract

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

`IOAuthProviderRegistry.GetProvider(provider)` selects the provider instance registered for a provider name.

## Registration

```csharp
services.AddPubSoftOAuthProviders<MyChannelConfigProvider>();
```

- `IOAuthChannelConfigProvider` is host-implemented — channel credentials (`OAuthChannelConfig`: AppId/AppSecret/RedirectUri/`ExtraJson`) come from your store; the library never reads secrets from its own configuration.
- Every provider gets a typed `HttpClient` under `PubSoft.Resilience.Http` policy (total/attempt timeouts, retry, circuit breaker).
- Alipay channels use RSA2 keys in `ExtraJson` rather than AppSecret — the provider validates accordingly; a malformed `sign` value fails closed.
- Twitter `code_challenge` is an explicit parameter (`OAuthAuthorizeUrlRequest.CodeChallenge`).

## Boundaries

Providers return raw vendor identity data — user creation, account binding, session/JWT issuance, relay-state machines, and login endpoints are host orchestration. Secrets never enter logs or exception messages. Native-AOT compatible.
Authorization URLs encode all query values (`app_id`, `state`, `scope`, `redirect_uri`) per parameter. Provider response bodies are capped at 1 MiB of actual bytes — multi-byte UTF-8 payloads cannot bypass the limit. Generic-provider code exchange and user-info results fail closed when the provider returns no non-empty `OpenId`; an access token by itself is not identity evidence. Non-2xx provider JSON responses are transport/protocol failures and are never parsed as identity payloads.

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftOAuthProviders` |

**(options & records)**

`AccessToken`, `AppId`, `AppSecret`, `AuthorizeUrl`, `AvatarUrl`, `ChannelType`, `CodeChallenge`, `CountryCode`, `Email`, `ExtraJson`, `Gender`, `HelpLink`, `HResult`, `IsDefault`, `Message`, `NickName`, `OpenId`, `PhoneNumber`, `Provider`, `Province`, `PurePhoneNumber`, `RedirectUri`, `RefreshToken`, `Scope`, `SessionKey`, `Source`, `State`, `Success`, `UnionId`, `UserId`

<!-- pubsoft:api-surface:end -->
