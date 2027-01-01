using System.Reflection;
using Xunit.Sdk;

namespace MagiCloud.Tests.E2E.Fixtures;

/// <summary>
/// Leaves each test's page on screen for a moment before it is torn down, so a
/// watched run can be followed end to end instead of flashing past. Does
/// nothing unless <c>MAGICLOUD_E2E_WATCH=1</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class HoldOnScreenAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest)
    {
        if (Environment.GetEnvironmentVariable("MAGICLOUD_E2E_WATCH") == "1")
        {
            Thread.Sleep(TimeSpan.FromSeconds(4));
        }
    }
}