// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

/// <summary>
/// AICSemi / UGREEN USB adapters (aicradio/, nekodrop-radio-aic.exe).
/// On-demand 2.4 GHz channel 6 / 20 MHz AWDL over WinUSB.
/// </summary>
public sealed class AicBackend : IVendorBackend
{
    public RadioVendor Vendor => RadioVendor.Aic;
    public string VendorId => "";
    public IReadOnlyList<string> PciVendorIds => [];
    public IReadOnlyList<string> UsbVendorIds => ["A69C"];
    public IReadOnlyList<IChipModule> Chips { get; } = [new Aic8800DcChip()];
    public IReadOnlyList<string> BuildArgs(IChipModule chip, RadioStart s)
    {
        var args = new List<string> { s.Channel.ToString(), "--width", s.Width.ToString() };
        args.AddRange(chip.ChipArgs(s));
        return args;
    }
}

/// <summary>UGREEN AIC8800DC (USB A69C:88DE, 2.4 GHz channel 6, single stream).</summary>
public sealed class Aic8800DcChip : IChipModule
{
    public ChipKind Kind => ChipKind.Aic8800Dc;
    public RadioVendor Vendor => RadioVendor.Aic;
    public string ExeName => "nekodrop-radio-aic.exe";
    public ChipTraits Traits { get; } = new() { Stop = RadioStop.ExitsOnPipeClose, SingleStream = true };
    public RadioOptions Supported(AdapterProfile profile) => RadioOptions.None;
    public int ChannelFor(int channel, string? country) => 6;
    public RadioStart Adapt(RadioStart s) => s with { Channel = 6, Width = 20 };
    public IEnumerable<string> ChipArgs(RadioStart s)
    {
        if (!string.IsNullOrEmpty(s.InstanceId))
        {
            yield return "--instance";
            yield return s.InstanceId;
        }
    }
}
