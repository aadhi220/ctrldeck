using CtrlDeck.Hub;

var path = Environment.GetEnvironmentVariable(HubSettings.EnvVar) is { Length: > 0 } p ? p : HubSettings.DefaultPath;
var settings = HubSettings.Load(path, out var problems);

var app = HubApp.Create(settings, new HubOptions(), b => b.WebHost.UseUrls(settings.Listen));
foreach (var problem in problems) app.Logger.SettingsProblem(problem);
app.Logger.Started(HubCore.Version, settings.Listen, settings.DataDir, path);

app.Run();
