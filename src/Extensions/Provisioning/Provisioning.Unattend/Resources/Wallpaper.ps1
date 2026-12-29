# Copia as imagens da mídia (pasta WinProvision de qualquer unidade) e aplica imagem única ou apresentação.
$wanted = Get-Content -LiteralPath "$PSScriptRoot\Wallpaper.json" -Raw -Encoding UTF8 | ConvertFrom-Json;
$root = "$env:LOCALAPPDATA\WinProvision\Wallpapers";
# Uma pasta nova por execução: a apresentação mostra exatamente estas imagens.
$folder = Join-Path $root ([Guid]::NewGuid().ToString('N').Substring(0, 12));
$null = New-Item -ItemType Directory -Force -Path $folder;
$drives = @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Root });

$index = 0;
$images = @(foreach ($relative in $wanted.files) {
    $source = $drives | ForEach-Object { Join-Path $_ "WinProvision\$relative" } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1;
    if ($source) {
        $target = Join-Path $folder ('{0:D3}_{1}' -f $index++, (Split-Path -Leaf $source));
        Copy-Item -LiteralPath $source -Destination $target -Force;
        $target;
    } else {
        Write-Host "Wallpaper not found on any drive: $relative";
    }
});
if (-not $images) { return }

$desktop = 'Registry::HKCU\Control Panel\Desktop';
Set-ItemProperty -LiteralPath $desktop -Name 'WallpaperStyle' -Value $wanted.style;
Set-ItemProperty -LiteralPath $desktop -Name 'TileWallpaper' -Value $wanted.tile;
$background = 'Registry::HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers';
if (-not (Test-Path -LiteralPath $background)) { $null = New-Item -Path $background -Force }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

// Os métodos seguem a ordem da vtable; os não usados só ocupam o lugar.
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWinProvisionWallpaper {
  void SetWallpaper(IntPtr monitorId, IntPtr wallpaper);
  void GetWallpaper(IntPtr monitorId, out IntPtr wallpaper);
  void GetMonitorDevicePathAt(uint index, out IntPtr monitorId);
  void GetMonitorDevicePathCount(out uint count);
  void GetMonitorRect(IntPtr monitorId, IntPtr rect);
  void SetBackgroundColor(uint color);
  void GetBackgroundColor(out uint color);
  void SetPosition(int position);
  void GetPosition(out int position);
  void SetSlideshow(IntPtr items);
  void GetSlideshow(out IntPtr items);
  void SetSlideshowOptions(uint options, uint slideshowTick);
}

public static class WinProvisionDesktop {
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  public static extern bool SystemParametersInfo(uint action, uint param, string value, uint flags);
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr idList, uint attributesIn, out uint attributesOut);
  [DllImport("shell32.dll")]
  static extern int SHCreateShellItemArrayFromIDLists(uint count, IntPtr[] idLists, out IntPtr array);

  public static void Slideshow(string folder, int position, uint milliseconds, bool shuffle) {
    var wallpaper = (IWinProvisionWallpaper) Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")));
    IntPtr idList, items;
    uint attributes;
    Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, IntPtr.Zero, out idList, 0, out attributes));
    try {
      Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists(1, new[] { idList }, out items));
      try { wallpaper.SetSlideshow(items); } finally { Marshal.Release(items); }
    } finally { Marshal.FreeCoTaskMem(idList); }
    wallpaper.SetSlideshowOptions(shuffle ? 1u : 0u, milliseconds);
    wallpaper.SetPosition(position);
  }
}
'@;

if ($images.Count -eq 1) {
    Set-ItemProperty -LiteralPath $background -Name 'BackgroundType' -Value 0 -Type 'DWord';
    if (-not [WinProvisionDesktop]::SystemParametersInfo(20, 0, $images[0], 3)) { Write-Host 'Windows refused the wallpaper.' }
} else {
    Set-ItemProperty -LiteralPath $background -Name 'BackgroundType' -Value 2 -Type 'DWord';
    [WinProvisionDesktop]::Slideshow($folder, $wanted.position, $wanted.minutes * 60000, $wanted.shuffle);
}

if ($wanted.lock) {
    $policy = 'Registry::HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop';
    if (-not (Test-Path -LiteralPath $policy)) { $null = New-Item -Path $policy -Force }
    Set-ItemProperty -LiteralPath $policy -Name 'NoChangingWallPaper' -Value 1 -Type 'DWord';
}
