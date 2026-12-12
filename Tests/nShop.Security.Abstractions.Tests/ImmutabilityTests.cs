using System.Reflection;
using nShop.Security.Abstractions;

namespace nShop.Security.Abstractions.Tests;

public class ImmutabilityTests
{
    [Fact]
    public void Public_properties_have_no_setters()
    {
        Assert.All(
            typeof(ActorIdentity).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic == true));
        Assert.All(
            typeof(RequestExecutionContext).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic == true));
        Assert.All(
            typeof(TenantExecutionContext).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic == true));
        Assert.All(
            typeof(SystemExecutionContext).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic == true));
    }

    [Fact]
    public void Base_request_context_cannot_be_derived_from_external_assemblies()
    {
        var constructors = typeof(RequestExecutionContext)
            .GetConstructors(
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic);

        Assert.All(
            constructors,
            constructor => Assert.False(constructor.IsPublic));
        Assert.Contains(
            constructors,
            constructor => constructor.GetParameters().Length == 1 &&
                            constructor.GetParameters()[0].ParameterType == typeof(ActorIdentity));
    }

    [Fact]
    public void Tenant_context_with_expression_preserves_equal_value()
    {
        var original = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.User, "user-1"));

        var copy = original with { };

        Assert.Equal(original, copy);
    }

    [Fact]
    public void System_context_with_expression_preserves_equal_value()
    {
        var original = new SystemExecutionContext(
            new ActorIdentity(ActorKind.System, "maintenance-job"));

        var copy = original with { };

        Assert.Equal(original, copy);
    }
}
