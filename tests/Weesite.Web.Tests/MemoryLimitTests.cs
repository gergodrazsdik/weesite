namespace Weesite.Web.Tests;

/// <summary>The memory limits the startup log states (F-0268).</summary>
internal sealed class MemoryLimitTests
{
    [Test]
    public async Task A_cgroup_limit_reads_as_bytes_and_no_limit_as_none()
    {
        await Assert.That(MemoryLimits.Parse("536870912\n")).IsEqualTo(536_870_912L);

        // v2 says max; v1 says the largest page-aligned 64-bit number.
        await Assert.That(MemoryLimits.Parse("max\n")).IsNull();
        await Assert.That(MemoryLimits.Parse("9223372036854771712")).IsNull();
        await Assert.That(MemoryLimits.Parse("")).IsNull();
    }

    [Test]
    public async Task A_limit_is_said_in_MiB()
    {
        await Assert.That(MemoryLimits.Describe(536_870_912L)).IsEqualTo("512 MiB");
        await Assert.That(MemoryLimits.Describe(0xC000000)).IsEqualTo("192 MiB");
        await Assert.That(MemoryLimits.Describe(null, "the GC's default")).IsEqualTo("the GC's default");
    }
}
