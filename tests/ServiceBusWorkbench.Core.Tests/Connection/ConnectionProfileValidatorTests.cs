using ServiceBusWorkbench.Core.Connection;

namespace ServiceBusWorkbench.Core.Tests.Connection;

public sealed class ConnectionProfileValidatorTests
{
    [Fact]
    public void Validate_accepts_default_local_emulator_profile()
    {
        ValidationResult result = ConnectionProfileValidator.Validate(ConnectionProfileDefaults.LocalEmulator);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_rejects_missing_profile_fields()
    {
        var profile = new ConnectionProfile("", "", "");

        ValidationResult result = ConnectionProfileValidator.Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains("Profile name is required.", result.Errors);
        Assert.Contains("Runtime connection string is required.", result.Errors);
        Assert.Contains("Administration connection string is required.", result.Errors);
    }

    [Fact]
    public void Validate_rejects_connection_strings_without_service_bus_endpoint()
    {
        var profile = new ConnectionProfile("Local", "UseDevelopmentEmulator=true;", "UseDevelopmentEmulator=true;");

        ValidationResult result = ConnectionProfileValidator.Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains("Runtime connection string must include an Endpoint=sb:// value.", result.Errors);
        Assert.Contains("Administration connection string must include an Endpoint=sb:// value.", result.Errors);
    }

    [Fact]
    public void Validate_rejects_an_administration_endpoint_of_another_namespace()
    {
        var profile = new ConnectionProfile("Azure",
            "Endpoint=sb://orders.servicebus.windows.net/;SharedAccessKeyName=Root;SharedAccessKey=secret",
            "Endpoint=sb://billing.servicebus.windows.net/;SharedAccessKeyName=Root;SharedAccessKey=secret");

        ValidationResult result = ConnectionProfileValidator.Validate(profile);

        Assert.Equal(["Administration connection string must use the runtime connection string's namespace, "
            + "orders.servicebus.windows.net; it names billing.servicebus.windows.net."], result.Errors);
    }

    [Fact]
    public void Validate_accepts_an_administration_endpoint_on_another_port_or_in_other_letter_case()
    {
        var profile = new ConnectionProfile("Azure",
            "Endpoint=sb://orders.servicebus.windows.net/;SharedAccessKeyName=Root;SharedAccessKey=secret",
            "Endpoint=sb://ORDERS.servicebus.windows.net:5300/;SharedAccessKeyName=Root;SharedAccessKey=secret");

        Assert.True(ConnectionProfileValidator.Validate(profile).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://orders.servicebus.windows.net")]
    [InlineData("orders.servicebus.windows.net/path")]
    [InlineData("Endpoint=sb://orders.servicebus.windows.net;")]
    [InlineData("orders.servicebus.windows.net:443")]
    public void Validate_rejects_invalid_azure_cli_namespace(string fullyQualifiedNamespace)
    {
        var profile = new ConnectionProfile(
            "Azure",
            "ignored",
            "ignored",
            ConnectionAuthenticationMode.AzureCli,
            fullyQualifiedNamespace);

        ValidationResult result = ConnectionProfileValidator.Validate(profile);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Validate_accepts_trimmed_azure_cli_namespace_and_ignores_connection_strings()
    {
        var profile = new ConnectionProfile(
            "Azure",
            "not a connection string",
            "not a connection string",
            ConnectionAuthenticationMode.AzureCli,
            " orders.servicebus.windows.net ");

        ValidationResult result = ConnectionProfileValidator.Validate(profile);

        Assert.True(result.IsValid);
    }
}
