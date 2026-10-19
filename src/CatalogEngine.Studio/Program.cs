using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using CatalogEngine.Studio;
using CatalogEngine.Studio.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Local tool: 127.0.0.1 unless told otherwise, and never another address without basic auth.
LocalBinding.Apply(builder);

builder.Services.Configure<StudioOptions>(builder.Configuration.GetSection(StudioOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StudioPaths>();
builder.Services.AddSingleton<StudioStore>();
builder.Services.AddSingleton<WorkspaceTargets>();
builder.Services.AddSingleton<ImportService>();
builder.Services.AddSingleton<PdfPageRenderer>();
builder.Services.AddSingleton<DemoSeeder>();
builder.Services.AddHttpClient(WorkspaceTargets.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(100));

// API keys of stores are encrypted at rest with keys kept in the data folder.
builder.Services.AddDataProtection().SetApplicationName("CatalogEngine.Studio");
builder.Services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(services => new ConfigureOptions<KeyManagementOptions>(options =>
    options.XmlRepository = new FileSystemXmlRepository(
        new DirectoryInfo(services.GetRequiredService<StudioPaths>().KeysDirectory),
        services.GetRequiredService<ILoggerFactory>())));

// Turkish and other non-ASCII text is written as is, not as character references.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options => options.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddRazorPages().AddViewLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    CultureInfo[] cultures = [new("en"), new("tr")];
    options.DefaultRequestCulture = new RequestCulture("en");
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    options.FallBackToParentCultures = true;
    options.FallBackToParentUICultures = true;
});

var maxUpload = (builder.Configuration.GetSection(StudioOptions.Section).Get<StudioOptions>() ?? new StudioOptions()).MaxUploadMegabytes * 1024L * 1024L;
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxUpload);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = maxUpload);

var app = builder.Build();

app.Services.GetRequiredService<StudioStore>().Migrate();
if (app.Services.GetRequiredService<IOptions<StudioOptions>>().Value.SeedDemo)
{
    app.Services.GetRequiredService<DemoSeeder>().EnsureDemo();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; form-action 'self'";
    return next(context);
});
app.UseMiddleware<BasicAuthMiddleware>();
app.UseRequestLocalization();
app.UseStaticFiles();
app.UseRouting();
app.MapRazorPages();
app.MapStudioEndpoints();

app.Run();

/// <summary>The entry point, visible to the tests' WebApplicationFactory.</summary>
public partial class Program;
