using System.Runtime.InteropServices;
using Zapret.Core.Wfp;
using Xunit;

namespace Zapret.Tests;

/// <summary>Struct layouts must match fwpmtypes.h on x64, or WFP calls corrupt memory.</summary>
public class WfpLayoutTests
{
    [Fact]
    public void Filter_struct_matches_native_x64_layout()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(200, Marshal.SizeOf<WfpNative.FWPM_FILTER0>());
        Assert.Equal(64, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.layerKey)));
        Assert.Equal(96, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.weight)));
        Assert.Equal(120, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.filterCondition)));
        Assert.Equal(128, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.action)));
        Assert.Equal(152, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.rawContextLo)));
        Assert.Equal(176, (int)Marshal.OffsetOf<WfpNative.FWPM_FILTER0>(nameof(WfpNative.FWPM_FILTER0.filterId)));
    }

    [Fact]
    public void Condition_and_sublayer_sizes_match()
    {
        Assert.Equal(40, Marshal.SizeOf<WfpNative.FWPM_FILTER_CONDITION0>());
        Assert.Equal(72, Marshal.SizeOf<WfpNative.FWPM_SUBLAYER0>());
        Assert.Equal(64, Marshal.SizeOf<WfpNative.FWPM_PROVIDER0>());
    }
}
