using NUnit.Framework;

namespace Tinyverse.World.Tests
{
    public class ImageUploadRulesTests
    {
        [TestCase("a", true)]
        [TestCase("sky_01-dusk", true)]
        [TestCase("abcdefghijklmnopqrstuvwxyz012345", true)] // 32
        [TestCase("abcdefghijklmnopqrstuvwxyz0123456", false)] // 33
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("Sky", false)]
        [TestCase("sky sun", false)]
        [TestCase("sky.png", false)]
        public void NamesFollowTheSpec(string name, bool valid)
        {
            Assert.That(ImageUploadRules.ValidName(name), Is.EqualTo(valid));
            Assert.That(ImageUploadRules.CheckName(name) == null, Is.EqualTo(valid));
        }

        [TestCase("/home/a/My Photo (2).JPG", "my-photo-2")]
        [TestCase("starry.png", "starry")]
        [TestCase("__Sky--Sun__.jpeg", "__sky--sun__")] // _ and - are valid, so they are kept
        [TestCase("ünïcode.png", "n-code")]
        [TestCase("!!!.png", "")]
        [TestCase(null, "")]
        public void ANameComesFromTheFileName(string path, string expected)
        {
            Assert.That(ImageUploadRules.NameFromFile(path), Is.EqualTo(expected));
        }

        [Test]
        public void ALongFileNameIsCutToTheNameLimitAndStaysValid()
        {
            string name = ImageUploadRules.NameFromFile("a-very-long-picture-name-that-goes-on-and-on-and-on.png");
            Assert.That(name.Length, Is.LessThanOrEqualTo(ImageUploadRules.MaxNameLength));
            Assert.That(ImageUploadRules.ValidName(name), Is.True);
            Assert.That(name, Does.Not.EndWith("-"));
        }

        [Test]
        public void SizeIsCheckedAgainstTheServerLimit()
        {
            Assert.That(ImageUploadRules.CheckSize(0), Is.Not.Null);
            Assert.That(ImageUploadRules.CheckSize(1), Is.Null);
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxBytes), Is.Null);
            string reason = ImageUploadRules.CheckSize(ImageUploadRules.MaxBytes + 1);
            Assert.That(reason, Does.Contain("limit is 512 KiB"));
        }
    }
}
