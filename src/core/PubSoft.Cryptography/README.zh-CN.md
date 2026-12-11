---
purpose: PubSoft.Cryptography 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-11
---

# PubSoft.Cryptography

[English](README.md) | **简体中文**

带密钥轮换支持的版本化 AEAD 加密——仅依赖 Microsoft.Extensions.Configuration/DI 抽象。

## Envelope 加密

```csharp
var ring = new MyKeyRing();                      // 宿主实现 IEncryptionKeyRing
var encryptor = new AesGcmEncryptor(ring);

var context = Encoding.UTF8.GetBytes($"{tenantId}:credential:{id}");
var ciphertext = encryptor.Encrypt(secret, context);   // pubsoft:v1:{keyId}:{nonce}:{data}:{tag}
var plaintext = encryptor.Decrypt(ciphertext, context);
```

- AES-256-GCM，随机 96-bit nonce、128-bit tag；AAD 绑定格式版本 + key id + 调用方 context
- key id 支持轮换：用当前 ring key 加密，解密按 envelope `keyId` 解析
- context 不匹配、密文/tag 被篡改、包封格式错误、密钥非 32 字节——全部 fail closed
- 内置 `ConfigEncryptionKeyRing` 解析 `EncryptionKeyRingOptions`（`ActiveKeyId` + `Keys:{id}=base64`）兜底；`IEncryptionKeyRing` 仍是集成契约——用你的 KMS/secret manager 实现；无内置默认密钥

## 密钥轮换与标准注册

```csharp
// 标准注册（Encryption:Keys / Encryption:ActiveKeyId / Encryption:LegacyKeyMaterial）
services.AddPubSoftCredentialEncryption(configuration);

// 单值轮换：legacy CBC 升级为版本化 envelope，ring 内旧 keyId 转为 ActiveKeyId
var rotated = service.Rotate(ciphertext, aad);
```

`Decrypt` 抛 `PubSoftDecryptionException`（`CryptographicException` 子类）——`Reason` 区分
`MalformedEnvelope`/`InvalidKeyId`/`UnknownKeyId`/`InvalidKeyLength`/`AuthenticationFailed`，
`KeyId` 携带信封内 keyId：key 漂移、tag 错配与格式损坏可直接分型，不再排障盲猜。

存量列迁移用 `PubSoftEncryptionMigrator.MigrateAsync(db)`（在 `PubSoft.EntityFrameworkCore`）——
AAD 从 `HasPubSoftEncryption` 写入的模型注解读，写入/迁移共用同一约定。无法解密的值默认
**跳过并计数**（`EncryptionMigrationReport.SkippedAmbiguous`），仅当确认确为明文才可用
`treatUndecryptableAsPlaintext` opt-in；更新按原值 compare-and-swap，并发写入者被跳过而非覆盖。
请在维护窗口运行，先验证备份。

## AesEncryptor — 单密钥工具（存量接口）

`AesEncryptor` 是早于包封格式的静态 AES-256-GCM 工具——`base64(iv || tag || ciphertext)`，无 key id、无轮换元数据、无 context 绑定：

```csharp
var key = AesEncryptor.GenerateSecretKey();   // 256-bit 随机，base64——存入 secret manager
var ciphertext = AesEncryptor.Encrypt(plaintext, key);
var plaintext = AesEncryptor.Decrypt(ciphertext, key);
```

- 密钥字符串仅经**单轮 SHA-256 长度归一**——无盐、无工作因子。只能传 `GenerateSecretKey()` 这类高熵随机密钥；人工选取或低熵密钥可被离线暴力破解（一个密文样本即可）。派生方式因密文兼容性冻结，无法升级为 KDF。
- 派生密钥字节在每次操作后清零；不可变的密钥字符串本身随宿主托管内存管理。
- 新设计应优先使用 `AesGcmEncryptor`（信封 key id 支持轮换、caller context 作 AAD）。

## 旧凭据迁移

`CredentialEncryptionService` 恒写 AEAD；仅当构造时显式提供旧密钥才能读旧 AES-CBC 格式。CBC 无完整性校验——被篡改的遗留密文会解出垃圾明文而不报错（仅 padding 损坏可检出）；迁移出的明文重新加密前按不可信输入对待。读取结果携带 `RequiresReEncryption` + `ReplacementCiphertext`——在宿主事务中持久化替代密文，服务不自行写存储。

细节与约束见[安全与密码学](../../../docs/security-cryptography.zh-CN.md)。

## SM3 / SM4（国密）

纯托管实现——无 BouncyCastle 依赖，AOT 安全：

```csharp
Sm3.HashHex("abc");                          // 66c7f0f4…8f4ba8e0（GB/T 32905 向量）
Sm3.HmacBase64(key, data);                   // HMAC-SM3 渠道签名
Sm4.EncryptEcbHex(hexKey, plaintext);        // SM4-ECB + PKCS7 → 小写 hex
Sm4.DecryptEcbHex(hexKey, cipherHex);
```

SM4-ECB 仅用于**存量互通**（银联/政务类协议）——ECB 会泄露明文分组模式，自行设计的加密场景一律用 AES-GCM 工具（新设计选 `AesGcmEncryptor`）。`DecryptEcb` 全量校验填充，非法输入抛 `CryptographicException`。

## ClientSigner — HMAC-SHA256 请求签名

签名串格式 `{method}\n{path}\n{timestamp}\n{nonce}\n{bodyHash}`，签名 = `Base64(HMAC-SHA256(secret, 签名串))`。

- `Sign`/`Verify` — 签名计算与常量时间比较
- `ComputeBodyHash` — 请求体 SHA-256 hex（无 body 为空串）
- `IsTimestampValid` — 校验时间戳在 ±5 分钟内；**timestamp 为 Unix 毫秒**
- `TimestampTolerance`/`NonceTtl` — 共享常量（5 分钟 / 10 分钟）

防重放**故意不含**：`ClientSigner` 不存 nonce。宿主须自行记录已用 nonce（如共享缓存以 nonce
为键、TTL=`NonceTtl`）并拒绝重复——`NonceTtl` 覆盖时间窗，过期签名无法重放。

约定 header：`X-Client-Id`、`X-Timestamp`、`X-Nonce`、`X-Signature`。
