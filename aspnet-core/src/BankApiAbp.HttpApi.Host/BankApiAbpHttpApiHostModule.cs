using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BankApiAbp.EntityFrameworkCore;
using BankApiAbp.MultiTenancy;
using Medallion.Threading;
using Medallion.Threading.Redis;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.OpenApi;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using StackExchange.Redis;
using Volo.Abp;
using Volo.Abp.Account;
using Volo.Abp.Account.Web;
using Volo.Abp.AspNetCore.ExceptionHandling;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc.AntiForgery;
using Volo.Abp.AspNetCore.Mvc.UI.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared;
using Volo.Abp.AspNetCore.MultiTenancy;
using Volo.Abp.AspNetCore.Serilog;
using Volo.Abp.Autofac;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Caching;
using Volo.Abp.Caching.StackExchangeRedis;
using Volo.Abp.DistributedLocking;
using Volo.Abp.EventBus.RabbitMq;
using Volo.Abp.Localization;
using Volo.Abp.Modularity;
using Volo.Abp.OpenIddict;
using Volo.Abp.Security.Claims;
using Volo.Abp.Swashbuckle;
using Volo.Abp.UI.Navigation.Urls;
using Volo.Abp.VirtualFileSystem;
using BankApiAbp.Banking.Messaging;
using BankApiAbp.Banking.Infrastructure;

namespace BankApiAbp;

[DependsOn(
    typeof(BankApiAbpHttpApiModule),
    typeof(AbpAutofacModule),
    typeof(AbpAspNetCoreMultiTenancyModule),
    typeof(BankApiAbpApplicationModule),
    typeof(BankApiAbpEntityFrameworkCoreModule),
    typeof(AbpAspNetCoreMvcUiLeptonXLiteThemeModule),
    typeof(AbpAccountWebOpenIddictModule),
    typeof(AbpAspNetCoreSerilogModule),
    typeof(AbpSwashbuckleModule),
    typeof(AbpDistributedLockingModule),
    typeof(AbpCachingStackExchangeRedisModule),
    typeof(AbpEventBusRabbitMqModule)
)]
public class BankApiAbpHttpApiHostModule : AbpModule
{
    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
        PreConfigure<OpenIddictBuilder>(builder =>
        {
            builder.AddValidation(options =>
            {
                options.AddAudiences("BankApiAbp");
                options.UseLocalServer();
                options.UseAspNetCore();
            });
        });

        var hostingEnvironment = context.Services.GetHostingEnvironment();
        var configuration = context.Services.GetConfiguration();

        var allowPasswordFlow = IsPasswordFlowAllowed(hostingEnvironment, configuration);

        PreConfigure<OpenIddictServerBuilder>(builder =>
        {
            if (allowPasswordFlow)
            {
                // Kullanıcı adı/şifre ile doğrudan token (password grant): yalnızca kayıtlı
                // client'larla (ör. BankApiAbp_Swagger). client_id göndermeyen istek token alamaz.
                builder.AllowPasswordFlow();
            }
            else
            {
                // ABP, OpenIddict'i password grant açık olarak yapılandırır. Production'da
                // kapatılır: uygulama kullanıcının şifresini hiç görmemeli, giriş yalnızca
                // tarayıcı yönlendirmeli "authorization code + PKCE" akışıyla yapılır.
                builder.Configure(options =>
                    options.GrantTypes.Remove(global::OpenIddict.Abstractions.OpenIddictConstants.GrantTypes.Password));
            }
        });

        if (IsLocalEnvironment(hostingEnvironment) &&
            configuration.GetValue<bool>("AuthServer:AllowInsecureHttp"))
        {
            // Sadece yerel ortamda (ör. docker compose ile http://localhost:8080) düz HTTP üzerinden
            // token alınabilsin diye. Production'da bu ayar dikkate alınmaz.
            PreConfigure<OpenIddictServerBuilder>(builder =>
            {
                builder.UseAspNetCore().DisableTransportSecurityRequirement();
            });
        }

        if (!IsLocalEnvironment(hostingEnvironment))
        {
            ProductionConfigurationGuard.Validate(configuration);

            // Geliştirme sertifikaları her makinede yeniden üretilir ve paylaşılmaz;
            // production'da token'lar gerçek bir sertifikayla imzalanmalı.
            PreConfigure<AbpOpenIddictAspNetCoreOptions>(options =>
            {
                options.AddDevelopmentEncryptionAndSigningCertificate = false;
            });

            PreConfigure<OpenIddictServerBuilder>(builder =>
            {
                builder.AddProductionEncryptionAndSigningCertificate(
                    configuration["AuthServer:CertificatePath"] ?? "openiddict.pfx",
                    configuration["AuthServer:CertificatePassPhrase"]!);

                builder.SetIssuer(new Uri(configuration["AuthServer:Authority"]!));
            });
        }
    }

    /// <summary>
    /// Password grant varsayılan olarak yalnızca yerel ortamlarda (Development, Test) açıktır.
    /// <c>AuthServer:AllowPasswordFlow</c> ile açıkça açılıp kapatılabilir.
    /// </summary>
    public static bool IsPasswordFlowAllowed(IWebHostEnvironment env, IConfiguration configuration)
        => configuration.GetValue<bool?>("AuthServer:AllowPasswordFlow") ?? IsLocalEnvironment(env);

    private static bool IsLocalEnvironment(IWebHostEnvironment env)
        => env.IsDevelopment() ||
           env.IsEnvironment("Test") ||
           env.IsEnvironment("RateLimitTest");

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        var configuration = context.Services.GetConfiguration();
        var env = context.Services.GetHostingEnvironment();

        ConfigureAuthentication(context);
        ConfigureBundles();
        ConfigureUrls(configuration);
        ConfigureConventionalControllers();
        ConfigureVirtualFileSystem(context);
        ConfigureCors(context, configuration);
        ConfigureSwaggerServices(context, configuration);
        ConfigureRedis(context, configuration);


        context.Services.AddHostedService<InboxProcessorWorker>();
        context.Services.AddHostedService<BankApiAbp.Reconciliation.LedgerReconciliationWorker>();
        context.Services.AddSingleton<TestFaultInjection>();


        Configure<AbpAntiForgeryOptions>(options =>
        {
            options.AutoValidate = false;
        });

        Configure<AbpExceptionHttpStatusCodeOptions>(options =>
        {
            options.Map("IDEMPOTENCY_KEY_REUSE_WITH_DIFFERENT_PAYLOAD", System.Net.HttpStatusCode.Conflict);
            options.Map("IDEMPOTENCY_IN_PROGRESS", System.Net.HttpStatusCode.Conflict);
            // Hesap kilidi süresi içinde alınamadı: geçici durum, istemci tekrar deneyebilir.
            options.Map("ACCOUNT_BUSY", System.Net.HttpStatusCode.Conflict);
            options.Map("ADJUSTMENT_STATE_CHANGED", System.Net.HttpStatusCode.Conflict);
        });

        context.Services.ConfigureApplicationCookie(options =>
        {
            options.Events.OnRedirectToLogin = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                }

                ctx.Response.Redirect(ctx.RedirectUri);
                return Task.CompletedTask;
            };

            options.Events.OnRedirectToAccessDenied = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                ctx.Response.Redirect(ctx.RedirectUri);
                return Task.CompletedTask;
            };
        });

        if (env.IsEnvironment("Test"))
        {
            Configure<AbpBackgroundJobOptions>(options =>
            {
                options.IsJobExecutionEnabled = false;
            });
        }
    }

    private void ConfigureRedis(ServiceConfigurationContext context, IConfiguration configuration)
    {
        var redisCfg = configuration["Redis:Configuration"];

        if (string.IsNullOrWhiteSpace(redisCfg))
            return;

        context.Services.AddSingleton<IConnectionMultiplexer>(_ =>
            ConnectionMultiplexer.Connect(redisCfg));

        Configure<AbpDistributedCacheOptions>(options =>
        {
            options.KeyPrefix = "BankApiAbp:";
        });

        context.Services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = redisCfg;
        });

        Configure<AbpDistributedLockOptions>(options =>
        {
            options.KeyPrefix = "BankApiAbp:";
        });

        context.Services.AddSingleton<IDistributedLockProvider>(sp =>
        {
            var mux = sp.GetRequiredService<IConnectionMultiplexer>();
            // Kilit beklenirken Redis yoklama aralığı. Kütüphanenin varsayılanı 10–800 ms'dir;
            // aynı hesaba yoğun istek geldiğinde kilit serbest kaldıktan sonra yüzlerce ms boşta
            // beklenmesine yol açıyordu. Transferler kısa sürdüğü için sık yoklama daha uygun.
            return new RedisDistributedSynchronizationProvider(
                mux.GetDatabase(),
                o => o.BusyWaitSleepTime(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(50)));
        });
    }

    private void ConfigureAuthentication(ServiceConfigurationContext context)
    {
        // Varsayılan şema Identity çerezidir. İstekte "Authorization: Bearer" varsa kimlik
        // doğrulama OpenIddict token doğrulamasına yönlendirilir. Böylece:
        //  - API çağrıları token ile çalışır; token yoksa /api altında 401 döner
        //    (ConfigureApplicationCookie içindeki OnRedirectToLogin),
        //  - /connect/authorize oturum yoksa giriş sayfasına yönlendirir. Varsayılan
        //    challenge şeması token doğrulaması olsaydı burada 401 dönerdi ve
        //    "authorization code + PKCE" ile giriş hiç çalışmazdı.
        context.Services.ForwardIdentityAuthenticationForBearer(
            OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);

        context.Services.Configure<AbpClaimsPrincipalFactoryOptions>(options =>
        {
            options.IsDynamicClaimsEnabled = true;
        });
    }

    private void ConfigureBundles()
    {
        Configure<AbpBundlingOptions>(options =>
        {
            options.StyleBundles.Configure(
                LeptonXLiteThemeBundles.Styles.Global,
                bundle =>
                {
                    bundle.AddFiles("/global-styles.css");
                });
        });
    }

    private void ConfigureUrls(IConfiguration configuration)
    {
        Configure<AppUrlOptions>(options =>
        {
            options.Applications["MVC"].RootUrl = configuration["App:SelfUrl"];
            options.RedirectAllowedUrls.AddRange(
                configuration["App:RedirectAllowedUrls"]?.Split(',') ?? Array.Empty<string>());

            options.Applications["Angular"].RootUrl = configuration["App:ClientUrl"];
            options.Applications["Angular"].Urls[AccountUrlNames.PasswordReset] = "account/reset-password";
        });
    }

    private void ConfigureVirtualFileSystem(ServiceConfigurationContext context)
    {
        var hostingEnvironment = context.Services.GetHostingEnvironment();

        if (!hostingEnvironment.IsDevelopment())
            return;

        // Geliştirmede lokalizasyon json'ları vb. derlemeye gerek kalmadan diskten okunur.
        // Yayınlanmış uygulamada (ör. Docker imajı) kaynak klasörleri yoktur; o zaman gömülü dosyalar kullanılır.
        string SourceDir(string project) =>
            Path.GetFullPath(Path.Combine(hostingEnvironment.ContentRootPath, "..", project));

        if (!Directory.Exists(SourceDir("BankApiAbp.Domain.Shared")))
            return;

        Configure<AbpVirtualFileSystemOptions>(options =>
        {
            options.FileSets.ReplaceEmbeddedByPhysical<BankApiAbpDomainSharedModule>(SourceDir("BankApiAbp.Domain.Shared"));
            options.FileSets.ReplaceEmbeddedByPhysical<BankApiAbpDomainModule>(SourceDir("BankApiAbp.Domain"));
            options.FileSets.ReplaceEmbeddedByPhysical<BankApiAbpApplicationContractsModule>(SourceDir("BankApiAbp.Application.Contracts"));
            options.FileSets.ReplaceEmbeddedByPhysical<BankApiAbpApplicationModule>(SourceDir("BankApiAbp.Application"));
        });
    }

    private void ConfigureConventionalControllers()
    {
        Configure<AbpAspNetCoreMvcOptions>(options =>
        {
            options.ConventionalControllers.Create(typeof(BankApiAbpApplicationModule).Assembly);
        });
    }

    private static void ConfigureSwaggerServices(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddAbpSwaggerGenWithOAuth(
            configuration["AuthServer:Authority"]!,
            new Dictionary<string, string>
            {
                { "BankApiAbp", "BankApiAbp API" }
            },
            options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "BankApiAbp API",
                    Version = "v1"
                });

                options.DocInclusionPredicate((docName, description) => true);
                options.CustomSchemaIds(type => type.FullName);
                options.OperationFilter<BankApiAbp.Swagger.IdempotencyHeaderOperationFilter>();
            });
    }

    private void ConfigureCors(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(builder =>
            {
                builder
                    .WithOrigins(
                        configuration["App:CorsOrigins"]?
                            .Split(",", StringSplitOptions.RemoveEmptyEntries)
                            .Select(o => o.RemovePostFix("/"))
                            .ToArray() ?? Array.Empty<string>())
                    .WithAbpExposedHeaders()
                    .SetIsOriginAllowedToAllowWildcardSubdomains()
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });
    }

    public override void OnApplicationInitialization(ApplicationInitializationContext context)
    {
        var app = context.GetApplicationBuilder();
        var env = context.GetEnvironment();

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        app.UseAbpRequestLocalization();

        if (!env.IsDevelopment() && !env.IsEnvironment("Test"))
        {
            // Hata sayfasına yönlendirme yalnızca tarayıcı sayfaları içindir. API istemcisi
            // 401/403/404 durum kodunu ve JSON gövdeyi olduğu gibi almalı, HTML hata sayfasına
            // 302 yönlendirmesi değil.
            app.UseWhen(
                ctx => !ctx.Request.Path.StartsWithSegments("/api"),
                branch => branch.UseErrorPage());
        }

        app.UseCorrelationId();
        app.MapAbpStaticAssets();
        app.UseRouting();
        app.UseCors();
        app.UseAuthentication();
        app.UseAbpOpenIddictValidation();

        if (MultiTenancyConsts.IsEnabled)
        {
            app.UseMultiTenancy();
        }

        app.UseRateLimiter();
        app.UseUnitOfWork();
        app.UseDynamicClaims();
        app.UseAuthorization();

        app.UseSwagger();
        app.UseAbpSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "BankApiAbp API");

            var configuration = context.ServiceProvider.GetRequiredService<IConfiguration>();
            c.OAuthClientId(configuration["AuthServer:SwaggerClientId"]);
            c.OAuthScopes("BankApiAbp");
            c.OAuthAdditionalQueryStringParams(new Dictionary<string, string>
            {
                ["audience"] = "BankApiAbp"
            });
            c.OAuthUsePkce();
        });

        app.UseAuditing();
        app.UseAbpSerilogEnrichers();
        app.UseConfiguredEndpoints();
    }
}