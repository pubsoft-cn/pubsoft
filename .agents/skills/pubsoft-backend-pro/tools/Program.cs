// PubSoft API 面反射探针 — T2 纪律的武器化："拿不准就反射枚举，比猜三轮编译快"。
// dump: ① 全部服务/中间件注册扩展签名 ② 关键类型构造器 ③ 与技能模板不符处一目了然。
using System.Reflection;

var assemblies = new[]
{
    "PubSoft.AspNetCore", "PubSoft.EntityFrameworkCore", "PubSoft.Authentication.Jwt.AspNetCore",
    "PubSoft.Authorization", "PubSoft.Domain", "PubSoft.Core", "PubSoft.DependencyInjection",
    "PubSoft.Auditing.EntityFrameworkCore", "PubSoft.Security.EntityFrameworkCore",
    "PubSoft.Messaging.Outbox", "PubSoft.Messaging.Outbox.EntityFrameworkCore",
    "PubSoft.Auditing.AspNetCore", "PubSoft.ClientCapabilities",
    "PubSoft.ClientCapabilities.AspNetCore", "PubSoft.ClientCapabilities.EntityFrameworkCore",
    "PubSoft.Tokens", "PubSoft.Security", "PubSoft.Security.Redis",
    "PubSoft.Monitoring", "PubSoft.AspNetCore.Docs"
};

foreach (var name in assemblies)
{
    Assembly asm;
    try { asm = Assembly.Load(name); }
    catch { Console.WriteLine($"── {name}: 加载失败（包未引用或版本不对）"); continue; }
    Console.WriteLine($"══ {name} ══");
    var exts = asm.GetTypes()
        .Where(t => t.IsAbstract && t.IsSealed && t.IsPublic)   // static 类
        .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        .Where(m => m.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false))
        .OrderBy(m => m.Name);
    foreach (var m in exts)
    {
        var ps = string.Join(", ", m.GetParameters().Select(p => $"{Nice(p.ParameterType)} {p.Name}{(p.HasDefaultValue ? " = …" : "")}"));
        var gen = m.IsGenericMethodDefinition ? "<" + string.Join(",", m.GetGenericArguments().Select(a => a.Name)) + ">" : "";
        Console.WriteLine($"  {m.Name}{gen}({ps})");
    }
}

foreach (var typeName in new[]
{
    "PubSoft.EntityFrameworkCore.PubSoftDbContext, PubSoft.EntityFrameworkCore",
    "PubSoft.Authorization.PermissionAuthorizationService, PubSoft.Authorization",
    "PubSoft.Authorization.PermissionDefinitionRegistry, PubSoft.Authorization",
})
{
    var t = Type.GetType(typeName);
    if (t is null) { Console.WriteLine($"── {typeName.Split(',')[0]}: 找不到"); continue; }
    Console.WriteLine($"══ {t.Name} 构造器 ══");
    foreach (var c in t.GetConstructors())
        Console.WriteLine($"  ({string.Join(", ", c.GetParameters().Select(p => $"{Nice(p.ParameterType)} {p.Name}"))})");
}

static string Nice(Type t) => t.IsGenericType
    ? t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(Nice)) + ">"
    : t.Name;
