---
purpose: PubSoft.Mapping 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-02
---

# PubSoft.Mapping

[English](README.md) | **简体中文**

`PubSoft.Mapping` 是零依赖对象映射器，编译并缓存表达式委托。不扫描程序集、不自动发现映射——名称匹配不够时在启动期显式注册配置。

## 自动映射

按精确名称匹配公共源/目标属性；支持双向 `Ms` 后缀约定：目标 `CreatedAtMs` 可读源 `CreatedAt`，目标 `CreatedAt` 可读源 `CreatedAtMs`。

```csharp
var dto = ObjectMapper.Map<Order, OrderDto>(order);
var dtos = ObjectMapper.MapList<Order, OrderDto>(orders);
```

`MapList` 只枚举一次源，引用类型目标保留 null 元素；`Map` 收到 null 源时返回目标默认值。

## 显式配置

映射前注册目标表达式、常量或忽略属性：

```csharp
ObjectMapper.Register<Order, OrderDto>(mapping => mapping
    .Map(destination => destination.DisplayName, source => source.Customer.Name)
    .Const(destination => destination.Currency, "USD")
    .Ignore(destination => destination.InternalNotes));
```

selector 必须直接指向公共可写目标属性，无效 selector 在注册期失败。同类型对重复注册会替换已编译映射——配置请在启动期完成，不要与请求并发竞争。

## 类型转换器

首次映射该类型对之前注册转换器：

```csharp
ObjectMapper.Convert<Money, string>(money => money.ToString());
```

转换器为进程级静态注册。源/目标类型不同且无内置转换时按属性查询转换器。内置转换：可赋值类型、nullable 包/解包（null nullable 映射为目标默认值）、表达式支持数值/枚举转换、`int`→`bool`（`0` 映射为 `true`，其他值为 `false`）、invariant `long`→`string`。数值/枚举转换不承诺 checked 范围校验；若溢出或域校验必须 fail-closed，请使用转换器或显式源表达式。不支持的转换在编译映射时失败。

## 运维注意

映射委托与转换器按类型对静态缓存。避免请求级配置，不要在转换器、映射表达式或常量中捕获 scoped 服务、租户或请求状态；缓存委托可能在进程期间持有捕获对象并跨调用复用。映射器新建目标实例并映射公共可写属性——不是深拷贝框架，不递归映射嵌套对象（除非显式表达式/转换器如此做）。

隐式 `Map`、`MapList` 和 `Register` API 均标记 `RequiresDynamicCode`。即使运行时会优先选择已注册 converter，调用带标记的 `Map` 仍会触发 AOT analyzer warning。若需无 warning 的 Native AOT 路径，请使用接收显式 mapper delegate 的 overload，以及对应的 `MapList` overload。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `PubSoft.Mapping`: `MappingBuilder<TSource, TDestination>` `ObjectMapper`

## 验证

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~MappingTests
bash scripts/verify-package-consumer.sh
```
