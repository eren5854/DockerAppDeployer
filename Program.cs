using DockerAppDeployer.Context;
using DockerAppDeployer.Services;
using DotNetEnv;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

// 1. .env dosyasını yükle
Env.Load();

var builder = WebApplication.CreateBuilder(args);

// 2. Zorunlu ayarları doğrula
var connectionString = builder.Configuration["DEFAULT_CONNECTION"]
    ?? throw new InvalidOperationException(".env dosyasında DEFAULT_CONNECTION tanımlı değil.");

var deploymentsRoot = builder.Configuration["DEPLOYMENTS_ROOT_PATH"]
    ?? throw new InvalidOperationException(".env dosyasında DEPLOYMENTS_ROOT_PATH tanımlı değil.");

// Ana dağıtım klasörü yoksa oluştur
Directory.CreateDirectory(deploymentsRoot);

// 3. PostgreSQL DbContext kaydı
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));

// 4. Cookie Authentication (Aşama 2'de Login ekranı ile bağlanacak)
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
    });

// Add services to the container.
builder.Services.AddControllersWithViews();

builder.Services.AddScoped<DeploymentService>();
builder.Services.AddScoped<GitDeploymentService>();

// Zip yükleme boyutu sınırı (Örn: 500 MB)
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 524_288_000;
});
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 524_288_000;
});

var app = builder.Build();

// Uygulama başlarken bekleyen migration varsa otomatik uygula
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.Migrate();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
