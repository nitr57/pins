using NINA.Performance;

/// <summary>
/// Runs the whole suite with the pins optimizations registered, as the application does.
/// </summary>
[SetUpFixture]
public class PerformanceModuleSetup {

    [OneTimeSetUp]
    public void RegisterPerformanceModule() {
        PerformanceModule.Register();
    }
}
