using System.Reflection;
using FavGCalSchedulerClone.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FavGCalSchedulerClone.Tests;

public sealed class ApplicationServiceRegistrationTests
{
    [Fact]
    public void ApplicationServiceProviderCanResolveStartupReminderService()
    {
        var factory = typeof(FavGCalSchedulerClone.App.App).GetMethod("CreateServiceProvider", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(factory);
        using var provider = Assert.IsType<ServiceProvider>(factory!.Invoke(null, null));

        var serviceChecker = provider.GetRequiredService<IServiceProviderIsService>();
        Assert.True(serviceChecker.IsService(typeof(IReminderRepository)));
    }
}
