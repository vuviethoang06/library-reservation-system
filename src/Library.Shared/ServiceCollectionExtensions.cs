using Library.Shared.Data;
using Library.Shared.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Shared;

public static class ServiceCollectionExtensions
{
    /// <summary>Đăng ký DbContext (PostgreSQL) và kết nối RabbitMQ từ cấu hình / biến môi trường.</summary>
    public static IServiceCollection AddLibraryInfrastructure(
        this IServiceCollection services, IConfiguration config, string clientName)
    {
        var cs = config.GetConnectionString("Library")
                 ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Library");

        services.AddDbContext<LibraryDbContext>(o =>
            o.UseNpgsql(cs, n => n.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null)));

        services.AddSingleton(RabbitMqOptions.From(config, clientName));
        services.AddSingleton<RabbitMqConnectionProvider>();
        return services;
    }
}
