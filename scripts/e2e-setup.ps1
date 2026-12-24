# Creates the disposable 1C infobase used by --e2e. Never touches registered or user infobases.
param([string]$Platform = '')
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'OneCAssist\e2e'
if (-not $Platform) {
    $Platform = Get-ChildItem 'C:\Program Files*\1cv8t\*\bin\1cv8t.exe', 'C:\Program Files*\1cv8\*\bin\1cv8.exe' -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Platform) { throw 'Платформа 1С не найдена' }
New-Item -ItemType Directory -Force $root | Out-Null
$base = Join-Path $root 'base'; $src = Join-Path $root 'src'; $log = Join-Path $root 'setup.log'

function Invoke-Platform([string]$Arguments) {
    $p = Start-Process $Platform -ArgumentList "$Arguments /Out `"$log`" /DisableStartupDialogs /DisableStartupMessages" -PassThru
    if (-not $p.WaitForExit(120000)) { $p.Kill(); throw "1С не завершилась за 120 секунд: $Arguments" }
    $text = Get-Content $log -Raw -ErrorAction SilentlyContinue
    if ($p.ExitCode -ne 0) { throw "1С: код $($p.ExitCode). $text" }
    if ($text) { Write-Host $text.Trim() }
}
function Write-Source([string]$Path, [string]$Text) {
    $full = Join-Path $src $Path
    New-Item -ItemType Directory -Force (Split-Path $full) | Out-Null
    [IO.File]::WriteAllText($full, $Text, (New-Object Text.UTF8Encoding $true))
}

# Always start from an empty base: object ids are generated anew. Fails if the test base is still open.
if (Test-Path $base) { Remove-Item $base -Recurse -Force -Confirm:$false }
Invoke-Platform "CREATEINFOBASE File=`"$base`""
if (Test-Path $src) { Remove-Item $src -Recurse -Force -Confirm:$false }
Invoke-Platform "DESIGNER /F`"$base`" /DumpConfigToFiles `"$src`""
Remove-Item (Join-Path $src 'ConfigDumpInfo.xml') -ErrorAction SilentlyContinue

$cfgPath = Join-Path $src 'Configuration.xml'
$cfg = [IO.File]::ReadAllText($cfgPath)
$open = [regex]::Match($cfg, '<MetaDataObject[^>]*>').Value
function New-Object1C([string]$Kind, [string]$Internal, [string]$Properties, [string]$Children) {
    $c = if ($Children) { "<ChildObjects>$Children</ChildObjects>" } else { '' }
    "<?xml version=`"1.0`" encoding=`"UTF-8`"?>`r`n$open<$Kind uuid=`"$([guid]::NewGuid())`">$Internal<Properties>$Properties</Properties>$c</$Kind></MetaDataObject>"
}
function New-Attribute([string]$Name, [string]$Type) {
    "<Attribute uuid=`"$([guid]::NewGuid())`"><Properties><Name>$Name</Name><Synonym/><Comment/><Type>$Type</Type></Properties></Attribute>"
}
function New-Module([string]$Name, [string]$Text) {
    Write-Source "CommonModules\$Name.xml" (New-Object1C 'CommonModule' '' "<Name>$Name</Name><Synonym/><Comment/><Global>false</Global><ClientManagedApplication>false</ClientManagedApplication><Server>true</Server><ExternalConnection>true</ExternalConnection><ClientOrdinaryApplication>false</ClientOrdinaryApplication><ServerCall>false</ServerCall><Privileged>false</Privileged><ReturnValuesReuse>DontUse</ReturnValuesReuse>" '')
    Write-Source "CommonModules\$Name\Ext\Module.bsl" $Text
}
$types = foreach ($t in @(('Object','CatalogObject'),('Ref','CatalogRef'),('Selection','CatalogSelection'),('List','CatalogList'),('Manager','CatalogManager'))) {
    "<xr:GeneratedType name=`"$($t[1]).Номенклатура`" category=`"$($t[0])`"><xr:TypeId>$([guid]::NewGuid())</xr:TypeId><xr:ValueId>$([guid]::NewGuid())</xr:ValueId></xr:GeneratedType>"
}
$string = '<v8:Type>xs:string</v8:Type><v8:StringQualifiers><v8:Length>25</v8:Length><v8:AllowedLength>Variable</v8:AllowedLength></v8:StringQualifiers>'
Write-Source 'Catalogs\Номенклатура.xml' (New-Object1C 'Catalog' "<InternalInfo>$($types -join '')</InternalInfo>" '<Name>Номенклатура</Name><Synonym/><Comment/><CodeLength>9</CodeLength><DescriptionLength>50</DescriptionLength>' ((New-Attribute 'Артикул' $string) + (New-Attribute 'Производитель' $string)))
New-Module 'ТестВвод' "`r`n"
New-Module 'ТестСервер' "Функция ПолучитьЦену(Товар, Дата = Неопределено) Экспорт`r`n`tВозврат 0;`r`nКонецФункции`r`n`r`nПроцедура ЗаписатьЦену(Товар, Цена) Экспорт`r`nКонецПроцедуры`r`n"
$cfg = $cfg.Replace('</ChildObjects>', "<CommonModule>ТестВвод</CommonModule><CommonModule>ТестСервер</CommonModule><Catalog>Номенклатура</Catalog></ChildObjects>")
$cfg = $cfg.Replace('<Name>Конфигурация</Name>', '<Name>OneCAssistE2E</Name>')
[IO.File]::WriteAllText($cfgPath, $cfg, (New-Object Text.UTF8Encoding $true))
Invoke-Platform "DESIGNER /F`"$base`" /LoadConfigFromFiles `"$src`" /UpdateDBCfg"
Write-Host "Готово: $base"
