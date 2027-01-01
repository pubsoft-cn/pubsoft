using PubSoft.Identity;

var user = new IdentityUser(42, " reader ", tenantId: 7, name: "Reader");
user.SetPasswordHash("opaque-password-hash");
var snapshot = IdentityUserSnapshot.FromUser(user);
if (snapshot.Id != 42 || snapshot.UserName != "reader" || snapshot.Name != "Reader" || snapshot.PhoneNumber is not null
    || user.NormalizedUserName != "READER" || user.TenantId != 7 || user.SecurityStamp.Length != 32)
    throw new InvalidOperationException("Identity package consumer smoke check failed.");

var login = IdentityUserLogin.CreateAppScoped(
    43, user.Id, "demo-provider", "demo-app", "demo-open-id", unionId: "demo-union-id", tenantId: 7);
var legacyLogin = new IdentityUserLogin(44, user.Id, "demo-provider", "legacy-open-id", tenantId: 7);
legacyLogin.CompleteAppScope("legacy-demo-app", "legacy-union-id");
if (login.AppId != "demo-app" || login.ProviderKey != "demo-open-id" || login.UnionId != "demo-union-id"
    || legacyLogin.AppId != "legacy-demo-app" || legacyLogin.UnionId != "legacy-union-id")
    throw new InvalidOperationException("Identity login consumer smoke check failed.");

Console.WriteLine("Isolated PubSoft.Identity consumer smoke check passed.");