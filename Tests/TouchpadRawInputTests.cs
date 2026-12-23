using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using LaptopedWM.Native;
using Xunit;

namespace LaptopedWM.Tests;

/// <summary>
/// Tests the pure pieces of <see cref="TouchpadRawInput"/> that can be exercised without a real
/// Raw Input handle or HID device: the HIDP_VALUE_CAPS layout mirror and the capability lookup
/// helpers (UsageOf / FindLogicalMax). Report/frame assembly itself requires a real preparsed-data
/// handle from hid.dll and is not covered here.
/// </summary>
public class TouchpadRawInputTests
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags AnyInstanceOrStatic =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly Type RawType = typeof(TouchpadRawInput);
    private static readonly Type NativeType = RawType.GetNestedType("Native", BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("TouchpadRawInput.Native not found");
    private static readonly Type CapsType = NativeType.GetNestedType("HidpValueCaps", AnyInstanceOrStatic)
        ?? throw new InvalidOperationException("HidpValueCaps not found");
    private static readonly Type UnionType = NativeType.GetNestedType("HidpValueCapsUnion", AnyInstanceOrStatic)
        ?? throw new InvalidOperationException("HidpValueCapsUnion not found");
    private static readonly Type RangeType = NativeType.GetNestedType("HidpRange", AnyInstanceOrStatic)
        ?? throw new InvalidOperationException("HidpRange not found");
    private static readonly Type NotRangeType = NativeType.GetNestedType("HidpNotRange", AnyInstanceOrStatic)
        ?? throw new InvalidOperationException("HidpNotRange not found");

    private static readonly MethodInfo UsageOfMethod = RawType.GetMethod("UsageOf", NonPublicStatic)
        ?? throw new InvalidOperationException("TouchpadRawInput.UsageOf not found");
    private static readonly MethodInfo FindLogicalMaxMethod = RawType.GetMethod("FindLogicalMax", NonPublicStatic)
        ?? throw new InvalidOperationException("TouchpadRawInput.FindLogicalMax not found");

    private static object NewBoxed(Type type) => Activator.CreateInstance(type, nonPublic: true)!;

    private static void SetField(Type type, object target, string field, object value) =>
        type.GetField(field, AnyInstanceOrStatic)!.SetValue(target, value);

    private static object MakeCaps(ushort usagePage, ushort linkCollection, bool isRange, ushort usage,
        int logicalMax = 0, int reportId = 0)
    {
        object caps = NewBoxed(CapsType);
        SetField(CapsType, caps, "UsagePage", usagePage);
        SetField(CapsType, caps, "LinkCollection", linkCollection);
        SetField(CapsType, caps, "IsRange", (byte)(isRange ? 1 : 0));
        SetField(CapsType, caps, "ReportId", (byte)reportId);
        SetField(CapsType, caps, "LogicalMax", logicalMax);

        object union = NewBoxed(UnionType);
        if (isRange)
        {
            object range = NewBoxed(RangeType);
            SetField(RangeType, range, "UsageMin", usage);
            SetField(UnionType, union, "Range", range);
        }
        else
        {
            object notRange = NewBoxed(NotRangeType);
            SetField(NotRangeType, notRange, "Usage", usage);
            SetField(UnionType, union, "NotRange", notRange);
        }
        SetField(CapsType, caps, "Anonymous", union);
        return caps;
    }

    private static ushort InvokeUsageOf(object caps) =>
        (ushort)UsageOfMethod.Invoke(null, new object?[] { caps })!;

    private static int? InvokeFindLogicalMax(IEnumerable<object> caps, ushort link, ushort usage)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(CapsType))!;
        foreach (object c in caps) list.Add(c);
        return (int?)FindLogicalMaxMethod.Invoke(null, new object?[] { list, link, usage });
    }

    // ---------- Interop struct layout (mirrored from hidpi.h) ----------

    [Fact]
    public void HidpValueCaps_LayoutMatchesThe72ByteHidpiLayout()
    {
        Assert.Equal(72, Marshal.SizeOf(CapsType));
        Assert.Equal(16, Marshal.SizeOf(UnionType));

        Assert.Equal(0, Marshal.OffsetOf(CapsType, "UsagePage").ToInt32());
        Assert.Equal(6, Marshal.OffsetOf(CapsType, "LinkCollection").ToInt32());
        Assert.Equal(12, Marshal.OffsetOf(CapsType, "IsRange").ToInt32());
        Assert.Equal(40, Marshal.OffsetOf(CapsType, "LogicalMin").ToInt32());
        Assert.Equal(44, Marshal.OffsetOf(CapsType, "LogicalMax").ToInt32());
        Assert.Equal(56, Marshal.OffsetOf(CapsType, "Anonymous").ToInt32());

        Assert.Equal(0, Marshal.OffsetOf(UnionType, "Range").ToInt32());
        Assert.Equal(0, Marshal.OffsetOf(UnionType, "NotRange").ToInt32());
        Assert.Equal(0, Marshal.OffsetOf(RangeType, "UsageMin").ToInt32());
        Assert.Equal(0, Marshal.OffsetOf(NotRangeType, "Usage").ToInt32());
    }

    // ---------- UsageOf ----------

    [Fact]
    public void UsageOf_NotRange_ReturnsUsageField()
    {
        object caps = MakeCaps(usagePage: 0x01, linkCollection: 3, isRange: false, usage: 0x30);

        Assert.Equal((ushort)0x30, InvokeUsageOf(caps));
    }

    [Fact]
    public void UsageOf_Range_ReturnsUsageMin()
    {
        object caps = MakeCaps(usagePage: 0x0D, linkCollection: 3, isRange: true, usage: 0x42);

        Assert.Equal((ushort)0x42, InvokeUsageOf(caps));
    }

    [Fact]
    public void UsageOf_AnyNonZeroIsRangeFlag_UsesRangeUsageMin()
    {
        object caps = MakeCaps(usagePage: 0x01, linkCollection: 0, isRange: false, usage: 0x30);
        SetField(CapsType, caps, "IsRange", (byte)2);
        object union = NewBoxed(UnionType);
        object range = NewBoxed(RangeType);
        SetField(RangeType, range, "UsageMin", (ushort)0x31);
        SetField(UnionType, union, "Range", range);
        SetField(CapsType, caps, "Anonymous", union);

        Assert.Equal((ushort)0x31, InvokeUsageOf(caps));
    }

    // ---------- FindLogicalMax ----------

    [Fact]
    public void FindLogicalMax_EmptyList_ReturnsNull()
    {
        Assert.Null(InvokeFindLogicalMax(Array.Empty<object>(), link: 1, usage: 0x30));
    }

    [Fact]
    public void FindLogicalMax_MatchesPageLinkAndUsage()
    {
        object x = MakeCaps(0x01, 2, false, 0x30, logicalMax: 3200);
        object y = MakeCaps(0x01, 2, false, 0x31, logicalMax: 2000);
        object otherPage = MakeCaps(0x0D, 2, false, 0x30, logicalMax: 999);
        object otherLink = MakeCaps(0x01, 5, false, 0x30, logicalMax: 777);

        var caps = new[] { otherPage, otherLink, x, y };

        Assert.Equal(3200, InvokeFindLogicalMax(caps, link: 2, usage: 0x30));
        Assert.Equal(2000, InvokeFindLogicalMax(caps, link: 2, usage: 0x31));
        Assert.Null(InvokeFindLogicalMax(caps, link: 2, usage: 0x32));
        Assert.Null(InvokeFindLogicalMax(caps, link: 9, usage: 0x30));
    }

    [Fact]
    public void FindLogicalMax_RangeCapMatchesByUsageMin()
    {
        object rangeCap = MakeCaps(0x01, 1, isRange: true, usage: 0x30, logicalMax: 4095);

        Assert.Equal(4095, InvokeFindLogicalMax(new[] { rangeCap }, link: 1, usage: 0x30));
        Assert.Null(InvokeFindLogicalMax(new[] { rangeCap }, link: 1, usage: 0x31));
    }

    [Fact]
    public void FindLogicalMax_ReturnsFirstMatchingCap()
    {
        object first = MakeCaps(0x01, 1, false, 0x30, logicalMax: 100);
        object second = MakeCaps(0x01, 1, false, 0x30, logicalMax: 200);

        Assert.Equal(100, InvokeFindLogicalMax(new[] { first, second }, link: 1, usage: 0x30));
    }
}
