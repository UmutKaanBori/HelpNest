# Geliştirme: depodaki eklenti klasörünü WordPress'e kopyalamadan bağlar (dizin bağlantısı / junction).
. "$PSScriptRoot\ortak.ps1"
$target = Join-Path $WpSite 'wp-content\plugins\helpnest'
if (Test-Path $target) {
    $item = Get-Item $target -Force
    if ($item.LinkType -eq 'Junction') { Write-Host "Zaten bağlı: $target"; return }
    throw "$target bağlantı değil, gerçek bir klasör. Elle kaldırın."
}
New-Item -ItemType Junction -Path $target -Target $PluginSrc | Out-Null
Write-Host "Bağlandı: $target -> $PluginSrc"
