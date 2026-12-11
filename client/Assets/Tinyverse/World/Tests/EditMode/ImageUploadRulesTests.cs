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
            Assert.That(reason, Does.Contain("512 KiB limit"));
        }

        [Test]
        public void TheSizeMessageDoesNotQuoteTheLength()
        {
            // The Android picker copies at most limit + 1 bytes, so a 7 MB file arrives as 1 MiB + 1 byte.
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxMeshBytes + 1, mesh: true),
                Is.EqualTo(ImageUploadRules.CheckSize(8 * ImageUploadRules.MaxMeshBytes, mesh: true)));
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxMeshBytes + 1, mesh: true), Does.Not.Contain("1025"));
        }

        [Test]
        public void TheGlbMagicMarksAMesh()
        {
            Assert.That(ImageUploadRules.IsGlb(new byte[] { (byte)'g', (byte)'l', (byte)'T', (byte)'F' }, 4), Is.True);
            Assert.That(ImageUploadRules.IsGlb(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, 4), Is.False);
            Assert.That(ImageUploadRules.IsGlb(new byte[] { (byte)'g', (byte)'l', (byte)'T', (byte)'F' }, 3), Is.False, "too short");
            Assert.That(ImageUploadRules.IsGlb(null, 0), Is.False);
        }

        [Test]
        public void AMeshIsCheckedAgainstTheMeshLimit()
        {
            Assert.That(ImageUploadRules.MaxMeshBytes, Is.EqualTo(1024 * 1024));
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxBytes + 1, mesh: true), Is.Null, "over the picture limit is fine for a mesh");
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxMeshBytes, mesh: true), Is.Null);
            Assert.That(ImageUploadRules.CheckSize(ImageUploadRules.MaxMeshBytes + 1, mesh: true), Does.Contain("The mesh is").And.Contain("1024 KiB limit"));
            Assert.That(ImageUploadRules.CheckSize(0, mesh: true), Is.Not.Null);
            Assert.That(ImageUploadRules.CheckName("Bad", mesh: true), Does.StartWith("A mesh name"));
            Assert.That(ImageUploadRules.CheckName("Bad"), Does.StartWith("A picture name"));
        }
    }
}
