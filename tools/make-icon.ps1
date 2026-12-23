# Draws app.ico again from the shield in src\Theme.cs: 32-bit bitmaps up to 64 pixels, PNG only for 256, as Windows'
# own icon guide says. Only needed after a change of that drawing. The build uses the file and never runs this.
#   powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$cs = Join-Path ([IO.Path]::GetTempPath()) "make-icon-$PID.cs"
[IO.File]::WriteAllText($cs, @'
using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.IO; using MastercraftSync;
public static class MakeIcon
{
    // one picture as an icon bitmap: header, the pixels from the bottom up, then the mask of the transparent ones
    static byte[] Dib(Bitmap b)
    {
        int n = b.Width, row = (n + 31) / 32 * 4;
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(n * n * 4 + row * n); w.Write(0L); w.Write(0L);
        for (int y = n - 1; y >= 0; y--) for (int x = 0; x < n; x++) w.Write(b.GetPixel(x, y).ToArgb());
        for (int y = n - 1; y >= 0; y--) { var m = new byte[row]; for (int x = 0; x < n; x++) if (b.GetPixel(x, y).A == 0) m[x / 8] |= (byte)(0x80 >> x % 8); w.Write(m); }
        return ms.ToArray();
    }
    public static void Write(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var all = new List<byte[]>();
        foreach (int s in sizes)
            using (var b = Theme.ShieldBitmap(s))
                if (s < 256) all.Add(Dib(b)); else using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); all.Add(ms.ToArray()); }
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) { byte d = (byte)(sizes[i] % 256); w.Write(d); w.Write(d); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(all[i].Length); w.Write(at); at += all[i].Length; }
            foreach (var p in all) w.Write(p);
        }
    }
}
'@)
try { Add-Type -Path (Join-Path $repo 'src\Theme.cs'), $cs -ReferencedAssemblies System.Drawing, System.Windows.Forms } finally { Remove-Item $cs }
[MakeIcon]::Write((Join-Path $repo 'app.ico'))
Get-FileHash (Join-Path $repo 'app.ico') -Algorithm SHA256 | Select-Object Hash, Path
