# Run after editing any of the .hlsl files. Commit the outputs so builds also work without a shader compiler.
# Uses the compiler Windows comes with (d3dcompiler_47.dll) - no Windows SDK needed.
param([string[]]$Entries = @('SkinVS', 'MeshPS', 'CompositeVS', 'CompositePS', 'ShapePS', 'LinePS', 'EffectVS', 'EffectPS', 'LiquidVS', 'LiquidPS', 'MoodVS', 'MoodPS', 'RoomVS', 'RoomPS', 'ProbeVS', 'ProbePS', 'FireVS', 'FirePS', 'FireGlowVS', 'FireGlowPS', 'FireLightVS', 'FireLightPS'))
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class ShaderCompiler {
    [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr size, string name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint flags2, out IntPtr code, out IntPtr errors);
    delegate IntPtr Get(IntPtr self);
    static byte[] Read(IntPtr blob) {
        var table = Marshal.ReadIntPtr(blob);
        var at = ((Get)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 3 * IntPtr.Size), typeof(Get)))(blob);
        var size = (int)((Get)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 4 * IntPtr.Size), typeof(Get)))(blob);
        var bytes = new byte[size]; Marshal.Copy(at, bytes, 0, size); return bytes;
    }
    public static byte[] Compile(string source, string entry, string target) {
        var src = Encoding.ASCII.GetBytes(source); IntPtr code, errors;
        var hr = D3DCompile(src, (IntPtr)src.Length, null, IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15, 0, out code, out errors);
        if (hr < 0) throw new Exception(errors == IntPtr.Zero ? hr.ToString("X8") : Encoding.ASCII.GetString(Read(errors)));
        return Read(code);
    }
}
'@
foreach ($entry in $Entries) {
    $file = switch -Wildcard ($entry) { 'Effect*' { 'Effects' } 'Liquid*' { 'Liquid' } 'Mood*' { 'Mood' } 'Room*' { 'Room' } 'Probe*' { 'Probe' } 'Fire*' { 'Fire' } default { 'SkinnedOverlay' } }
    $source = [IO.File]::ReadAllText("$PSScriptRoot\$file.hlsl")
    $target = if ($entry.EndsWith('VS')) { 'vs_5_0' } else { 'ps_5_0' }
    [IO.File]::WriteAllBytes("$PSScriptRoot\$entry.cso", [ShaderCompiler]::Compile($source, $entry, $target))
    "$entry compiled"
}
