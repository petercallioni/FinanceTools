using FinanceTools.Components;
using FinanceTools.Components.Account;
using FinanceTools.Data;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net;
using FinanceTools.Services.MarketData;

namespace FinanceTools
{
    public class Program
    {
        public static void Main(string[] args)
        {
            // The host environment supplies the default culture; the TrueNAS
            // container has no locale set, so CurrentCulture fell back to the
            // invariant culture (currency symbol is U+00A4, not "$") and money
            // rendered with the wrong symbol. Pin en-AU: locale-independent,
            // correct for AUD, and fixes money/date formatting app-wide.
            CultureInfo australianCulture = CultureInfo.GetCultureInfo("en-AU");
            CultureInfo.DefaultThreadCurrentCulture = australianCulture;
            CultureInfo.DefaultThreadCurrentUICulture = australianCulture;

            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

            string? knownProxyIp = builder.Configuration["ReverseProxy:KnownProxy"];
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                if (!string.IsNullOrWhiteSpace(knownProxyIp))
                {
                    options.KnownProxies.Add(IPAddress.Parse(knownProxyIp));
                }
            });

            // Add services to the container.
            builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

            builder.Services.AddCascadingAuthenticationState();
            builder.Services.AddScoped<IdentityRedirectManager>();
            builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

            builder.Services.AddAuthentication(options =>
                {
                    options.DefaultScheme = IdentityConstants.ApplicationScheme;
                    options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
                })
                .AddIdentityCookies();

            string connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
            builder.Services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite(connectionString));
            builder.Services.AddDatabaseDeveloperPageExceptionFilter();
            builder.Services.AddHostedService<SharePriceUpdateService>();

            // Share-price quotes are scraped from the ASX market-data API (see
            // AsxSharePriceProvider). Exactly one ISharePriceProvider must be
            // registered or SharePriceUpdateService skips its update cycles.
            builder.Services.AddHttpClient(AsxSharePriceProvider.ClientName, AsxSharePriceProvider.ConfigureClient);
            builder.Services.AddSingleton<ISharePriceProvider, AsxSharePriceProvider>();

            builder.Services.AddIdentityCore<ApplicationUser>(options =>
                {
                    options.SignIn.RequireConfirmedAccount = false;
                    options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
                })
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddSignInManager()
                .AddDefaultTokenProviders();

            builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

            WebApplication app = builder.Build();
            app.UseForwardedHeaders();

            using (IServiceScope scope = app.Services.CreateScope())
            {
                ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.Database.Migrate();
            }

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseMigrationsEndPoint();
            }
            else
            {
                app.UseExceptionHandler("/Error");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
            app.UseHttpsRedirection();

            app.UseAntiforgery();

            app.MapStaticAssets();
            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode();

            // Add additional endpoints required by the Identity /Account Razor components.
            app.MapAdditionalIdentityEndpoints();

            app.Run();
        }
    }
}
