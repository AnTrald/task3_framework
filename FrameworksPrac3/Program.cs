using System.Threading.RateLimiting;
using FrameworksPrac3.Config;
using FrameworksPrac3.Domain;
using FrameworksPrac3.Middlewares;
using FrameworksPrac3.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

var switchMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["--mode"] = "App:Mode",
    ["--origins"] = "App:TrustedOrigins",
    ["--readPerMinute"] = "App:RateLimits:ReadPerMinute",
    ["--writePerMinute"] = "App:RateLimits:WritePerMinute"
};

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.Sources.Clear();
builder.Configuration
    .AddJsonFile("FrameworksPrac3/appsettings.json", optional: false, reloadOnChange: false)
    .AddEnvironmentVariables(prefix: "PR3_")
    .AddCommandLine(args, switchMappings);

var options = new AppOptions();
builder.Configuration.GetSection("App").Bind(options);

var errors = AppOptionsValidator.Validate(options);
if (errors.Count > 0)
{
    var text = string.Join(Environment.NewLine, errors.Select(e => "- " + e));
    Console.Error.WriteLine("Запуск остановлен из за некорректных настроек");
    Console.Error.WriteLine(text);
    throw new InvalidOperationException("Некорректные настройки приложения");
}

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IProductRepository, InMemoryProductRepository>();

builder.Services.AddCors(cors =>
{
    cors.AddPolicy("TrustedOrigins", policy =>
    {
        policy.WithOrigins(options.TrustedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

builder.Services.AddRateLimiter(limiter =>
{
    limiter.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsync("Слишком много запросов", token);
    };

    limiter.AddPolicy("read", httpContext =>
    {
        var key = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.RateLimits.ReadPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }
        );
    });

    limiter.AddPolicy("write", httpContext =>
    {
        var key = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.RateLimits.WritePerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }
        );
    });
});

var app = builder.Build();

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseCors("TrustedOrigins");
app.UseRateLimiter();
app.UseMiddleware<ErrorHandlingMiddleware>();

app.MapGet("/api/goods", (IProductRepository repo, AppOptions appOptions) =>
{
    if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Запрошены все товары");
    return Results.Ok(repo.GetAll());
})
.RequireRateLimiting("read");

app.MapGet("/api/goods/find/{id:guid}", (Guid id, IProductRepository repo, AppOptions appOptions) =>
{
    var item = repo.GetById(id);
    if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Запрошен товар {id}");
    if (item is null)
    {
        if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Товар {id} не найден");
        throw new ArgumentException("Товар не найден");
    }
    return Results.Ok(item);
})
.RequireRateLimiting("read");

app.MapGet("/api/goods/total", (IProductRepository repo, AppOptions appOptions) =>
{
    var total = repo.GetCount();
    if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Запрошено количество товаров");
    return Results.Ok(new { totalItems = total });
})
.RequireRateLimiting("read");

app.MapPost("/api/goods", (HttpContext ctx, CreateItemRequest request, IProductRepository repo, AppOptions appOptions) =>
{
    if (string.IsNullOrWhiteSpace(request.Name))
    {
        if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} ОШИБКА: пустое имя товара");
        throw new ArgumentException("Название товара обязательно");
    }

    if (request.Price < 0)
    {
        if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} ОШИБКА: отрицательная цена {request.Price}");
        throw new ArgumentException("Цена не может быть отрицательной");
    }

    var created = repo.Create(request.Name.Trim(), request.Price);
    var location = $"/api/goods/find/{created.Id}";
    ctx.Response.Headers.Location = location;

    return Results.Created(location, created);
})
.RequireRateLimiting("write");

app.MapDelete("/api/goods/remove/{id:guid}", (Guid id, IProductRepository repo, AppOptions appOptions) =>
{
    var result = repo.DeleteById(id);
    if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Запрошено удаление товара {id}");
    if (!result)
    {
        if (appOptions.Mode == AppMode.Учебный) Console.WriteLine($"{DateTime.Now:u} Товар {id} не найден для удаления");
        throw new ArgumentException("Товар не найден");
    }
    return Results.Ok(result);
})
.RequireRateLimiting("write");

app.MapGet("/api/info/mode", (AppOptions o) => Results.Ok(new { mode = o.Mode.ToString() }))
.RequireRateLimiting("read");

app.Run();

public partial class Program { }