using DotNet.Testcontainers.Builders;

namespace Cleanuparr.Infrastructure.Transmission.Tests.Contract;

/// <summary>
/// Debian 13 ships Transmission 4.1.0-beta.2, which has no linuxserver image and reports speed limits as floats.
/// </summary>
public sealed class TransmissionFixture410Beta2 : TransmissionFixture
{
    private const string Image = "debian:trixie";

    private const string Settings =
        "{\"rpc-bind-address\":\"0.0.0.0\",\"rpc-whitelist-enabled\":false,\"rpc-authentication-required\":true,"
        + "\"rpc-username\":\"" + Username + "\",\"rpc-password\":\"" + Password + "\"}";

    private const string StartScript =
        "apt-get update && apt-get install -y transmission-daemon=4.1.0~beta2+dfsg-3+deb13u2"
        + " && mkdir -p /cfg && echo '" + Settings + "' > /cfg/settings.json"
        + " && exec transmission-daemon -f -g /cfg";

    public TransmissionFixture410Beta2()
        : base(Image)
    {
    }

    protected override ContainerBuilder CreateContainerBuilder()
    {
        return new ContainerBuilder(Image)
            .WithEntrypoint("sh", "-c", StartScript);
    }
}
