using CortexCommand.Core.Services; // Für deine geteilten Services
using CortexCommand.Server.Components;

var builder = WebApplication.CreateBuilder(args);

// 1. Blazor Services hinzufügen
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// 2. Deine Shared Services registrieren (identisch zur WPF-App)
// Hier musst du ggf. IStorageProvider für den Server anpassen, 
// falls der Server anders speichert als die WPF-App.
// In der Methode, wo du Services registrierst:
builder.Services.AddHttpClient(); // Wichtig für IHttpClientFactory
builder.Services.AddSingleton<CameraTunnelService>();
builder.Services.AddScoped<IStorageProvider, ServerFileStorageProvider>();
builder.Services.AddScoped<DatabaseService<MachineConfig>>();
builder.Services.AddScoped(sp => new MoonrakerService("127.0.0.1"));
builder.Services.AddSingleton<CortexGRBLService>(sp => new CortexGRBLService("ws://localhost:7125"));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

// WICHTIG: MapStaticAssets sorgt dafür, dass _content/CortexCommand.RCL/... gefunden wird
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    // 3. Dem Server sagen, dass die Seiten (.razor) in der RCL liegen!
    .AddAdditionalAssemblies(typeof(CortexCommand.RCL.Routes).Assembly);

app.Run();