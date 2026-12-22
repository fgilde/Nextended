using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Nextended.Core.Extensions;

namespace Nextended.Core.Tests
{
    [TestClass]
    public class AssemblyVersionTests
    {
        // About pages read it: Nextended.Core used to state no version at all
        [TestMethod]
        public void The_assembly_states_its_package_version()
        {
            var version = typeof(ObjectExtensions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

            Assert.IsNotNull(version);
            Assert.IsTrue(System.Version.TryParse(version.Split('+')[0].Split('-')[0], out var number) && number.Major >= 10, version);
        }
    }
}
