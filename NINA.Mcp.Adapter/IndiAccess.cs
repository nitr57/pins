// SPDX-License-Identifier: MPL-2.0

using NINA.INDI;
using NINA.INDI.Catalogue;
using NINA.INDI.Enums;
using NINA.INDI.Protocol;

namespace NINA.Mcp.Adapter;

/// <summary>What the observatory needs of pins' INDI client and driver catalogue, so that tests run without a server.</summary>
public interface IIndiAccess {

    Task<IReadOnlyList<IndiDriverEntry>> GetDriversAsync(bool rescan, CancellationToken cancellationToken);

    /// <summary>Whether indiserver can start a driver the catalogue does not list (a path or a chained server).</summary>
    bool IsStartable(string driver);

    Task<IndiSetupReport> CheckSetupAsync(CancellationToken cancellationToken);

    /// <summary>Starts indiserver if its start failed before; does nothing while it runs.</summary>
    /// <returns>Whether the server is ready.</returns>
    Task<bool> EnsureServerAsync(CancellationToken cancellationToken);

    /// <summary>Names of the devices a running driver reported that have one of <paramref name="interfaces"/>.</summary>
    IReadOnlyList<string> GetDevicesOf(string driver, DeviceInterface interfaces);

    IReadOnlyList<INDIMessage> GetMessages();
}

/// <summary><see cref="IIndiAccess"/> on pins' singletons.</summary>
internal sealed class IndiAccess : IIndiAccess {

    public Task<IReadOnlyList<IndiDriverEntry>> GetDriversAsync(bool rescan, CancellationToken cancellationToken) {
        return rescan
            ? IndiDriverCatalogue.Instance.RescanAsync(cancellationToken)
            : IndiDriverCatalogue.Instance.GetDriversAsync(cancellationToken);
    }

    public bool IsStartable(string driver) {
        return IndiDriverCatalogue.IsStartable(driver);
    }

    public Task<IndiSetupReport> CheckSetupAsync(CancellationToken cancellationToken) {
        return IndiSetup.CheckAsync(cancellationToken);
    }

    public Task<bool> EnsureServerAsync(CancellationToken cancellationToken) {
        return INDIClient.Instance.RetryServerStartAsync(cancellationToken);
    }

    public IReadOnlyList<string> GetDevicesOf(string driver, DeviceInterface interfaces) {
        return INDIClient.Instance.GetDeviceSnapshots()
            .Where(device => device.DriverExec == driver && ((DeviceInterface)device.Interface & interfaces) != 0)
            .Select(device => device.Device)
            .ToList();
    }

    public IReadOnlyList<INDIMessage> GetMessages() {
        return INDIClient.Instance.GetMessages();
    }
}
