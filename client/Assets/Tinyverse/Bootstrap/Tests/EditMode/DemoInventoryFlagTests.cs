using NUnit.Framework;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The <c>--demo-inventory</c> option is parsed like the other demo options.</summary>
    public sealed class DemoInventoryFlagTests
    {
        [Test]
        public void DemoInventory_IsAnOption()
        {
            Assert.IsTrue(CommandLine.Parse(new[] { "--demo-inventory" }).DemoInventory);
            Assert.IsFalse(CommandLine.Parse(new string[0]).DemoInventory);
        }
    }
}
