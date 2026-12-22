# 加密与凭证保护 — 落库机密/密钥轮换/请求签名（PubSoft.Cryptography）

> 触发面：第三方系统的 API key/连接串/refresh token 要落库、对接方要求国密或签名验签、
> 历史系统有旧格式密文要迁移。这类需求缺席时消费者必自造——自造crypto的坑密度
> 是全框架最高：ECB 滥用、密钥硬编码、无轮换元数据、密文跨上下文搬运。框架件全在 core 层，
> 零 ASP.NET 依赖，正确性语义已内建。

## 一、选型路由（先定场景再选件）

| 场景 | 件 | 理由 |
|---|---|---|
| 新设计：凭证/PII 落库加密 | `AesGcmEncryptor` 或 `CredentialEncryptionService` | 版本化信封+keyId 轮换元数据+AAD 上下文绑定 |
| 有旧 CBC 密文要迁移 | `CredentialEncryptionService` | 读旧写新一体，迁移零停机 |
| 对接方要求 HMAC-SHA256 签名验签 | `ClientSigner` | 签名串规约+常量时间比对已内建 |
| 对接方要求国密（银联/政务系） | `Sm3`/`Sm4` | 纯托管无 BouncyCastle 依赖，AOT 安全 |
| 给新设计选型 | ❌ `AesEncryptor`/`Sm4Ecb` | 遗留面/互操作专用——见反模式 |

## 二、装配（源码核对）

```csharp
services.AddPubSoftCredentialEncryption(configuration);   // 默认读 "Encryption" 节
```
```jsonc
// 配置形状——三件全部必填，缺一启动即抛(fail-closed):
// Encryption:ActiveKeyId      当前加密用 keyId
// Encryption:Keys:{id}        keyId => base64 编码的 32 字节密钥
// Encryption:LegacyKeyMaterial  旧格式回退密钥——绿地系统也要给值(不填即抛);
//                               给个随机串即可,永不被用到,但这是必填项不是可选项
```
DI 面：`IEncryptionKeyRing` / `AesGcmEncryptor` / `CredentialEncryptionService` 三件套单例。

## 三、正确性语义（自造必错点）

1. **AAD 上下文绑定是防搬运不是装饰**——`Encrypt(plaintext, aad)` 的 aad 参数
   (`ReadOnlySpan<byte>`)把密文绑死在调用上下文：解密必须供给**同一字节序列**否则
   AuthenticationFailed。正路：从租户+用途派生（如 `tenant:{id}:credential` 的 UTF8 字节），
   密文被搬到别的租户/别的用途下直接解不开。**不传 aad=放弃这层防护**。
2. **密钥轮换是信封自带的**——密文形如 `pubsoft:v1:{keyId}:{nonce}:{data}:{tag}`，
   加密用 ActiveKeyId，解密按信封里的 keyId 取钥。轮换操作序：新 key 进 Keys →
   ActiveKeyId 指向新 key → 存量密文惰性 `Rotate()` 或下次写入自然升级 →
   旧 key 待全部迁移完才准删。**删还有密文在用的 keyId=那些密文永久死亡**。
3. **旧格式迁移：服务永不写库**——`Decrypt` 返回 `DecryptedCredential(Plaintext,
   RequiresReEncryption, ReplacementCiphertext)`；`RequiresReEncryption=true` 时
   **宿主必须把 ReplacementCiphertext 存回自己的事务**。服务只管算不管存——
   遗忘持久化=每次读到旧密文每次重算，迁移永远不完。判别：`pubsoft:` 前缀走信封，
   无前缀走 legacy CBC。
4. **失败的密文 fail-closed**——篡改/错上下文/未知 keyId 全部抛
   `PubSoftDecryptionException`（`Reason` 枚举五态可查）。**不要 catch 后当空值处理**——
   解不开就是解不开，静默吞掉是把数据损坏伪装成数据缺失。
5. **密钥材料的存放是分层的**——`ConfigEncryptionKeyRing` 读配置是 dev/小规模正路；
   生产应自己实现 `IEncryptionKeyRing` 接 KMS/secret manager（契约就一个方法面，
   框架明说这是 integration contract）。密钥**永不进日志**——键名对齐脱敏后缀表
   （见 logging-observability），signkey/token 后缀已覆盖。

## 四、ClientSigner 请求签名（对接方验签场景）

```csharp
var sig = ClientSigner.Sign(secret, method, path, timestamp, nonce, bodyHash);
// 签名串规约: Base64(HMAC-SHA256(secret, "{method}\n{path}\n{timestamp}\n{nonce}\n{bodyHash}"))
// 头部约定: X-Client-Id / X-Timestamp / X-Nonce / X-Signature (常量都在类上)
```
**宿主责任（框架明说不管的）**：ClientSigner **不存 nonce、不做重放保护**。
验签侧必须自己记已用 nonce（缓存键=nonce，TTL=`NonceTtl` 10 分钟）拒绝重复——
时间窗 ±5 分钟(`TimestampTolerance`)内无 nonce 记录=重放敞口。
`IsTimestampValid` 的 timestamp 是 **Unix 毫秒**不是秒——单位错了全验签失败。

## 五、国密互操作（SM3/SM4）

```csharp
Sm3.HashHex(data);            // 杂凑
Sm3.HmacBase64(key, data);    // 通道签名
Sm4.EncryptEcbHex(hexKey, plaintext);  // ⚠ 互操作专用
```
**SM4-ECB 只在对接方规约强制时使用**——ECB 泄露明文块模式，自己设计的任何东西
都该用 AesGcmEncryptor。这不是口味问题是密码学正确性。

## 反模式速查

| 反模式 | 正解 |
|---|---|
| 新设计用 `AesEncryptor` 静态类 | 遗留面：密钥派生是单遍 SHA-256 无工作因子且**冻结不可升级**——人脑想的密钥一次密文样本即可离线爆破。只许喂 `GenerateSecretKey()` 级高熵随机钥；新设计一律 AesGcmEncryptor |
| 自写 AES/Base64 拼加密 | 信封格式/轮换/AAD 全没有，等于重造所有坑 |
| 密钥写进代码/仓库 | 配置或 KMS；appsettings 只放 dev 占位 |
| 不传 AAD 图省事 | 密文跨上下文可搬运=加密半价 |
| catch 解密异常当空值 | 数据损坏伪装成缺失——fail-closed 语义被吞 |
| 迁移时只解不存 Replacement | 迁移永远不完，旧密钥永远删不掉 |
| 验签不记 nonce | 5 分钟窗内重放敞口全开 |
