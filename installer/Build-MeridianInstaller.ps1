param(
 [Parameter(Mandatory)][string]$AppOutput,
 [Parameter(Mandatory)][string]$Wix,
 [Parameter(Mandatory)][string]$OutputMsi,
 [string]$Version = '1.2.1',
 [switch]$UnsignedPreview,
 [string]$SignTool,
 [string]$SigningThumbprint,
 [uri]$TimestampUri
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if($Version -notmatch '^\d+\.\d+\.\d+$'){ throw 'Use a three-part MSI version.' }
$app=(Resolve-Path -LiteralPath $AppOutput).Path.TrimEnd('\')
$out=[IO.Path]::GetFullPath($OutputMsi)
if([IO.Path]::GetExtension($out) -ne '.msi'){throw 'Output must be an MSI.'}
if(Test-Path -LiteralPath $out){throw 'Choose a new output path.'}
foreach($required in 'Meridian.Shell.exe','Meridian.Shell.dll','Meridian.Core.dll','App.xbf','MainWindow.xbf','SettingsWindow.xbf','resources.pri') {
 if(!(Test-Path -LiteralPath (Join-Path $app $required) -PathType Leaf)){ throw "Missing required app file: $required" }
}
function AssertMeridianSignature([string]$path) {
 $sig=Get-AuthenticodeSignature -LiteralPath $path
 if($sig.Status -ne 'Valid' -or !$sig.SignerCertificate -or
    $sig.SignerCertificate.Thumbprint -ne $SigningThumbprint -or !$sig.TimeStamperCertificate){
   throw "Trusted, timestamped Meridian publisher signature is missing on $([IO.Path]::GetFileName($path))."
 }
}
function SignMeridianFile([string]$path) {
 & $SignTool sign /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampUri.AbsoluteUri /td SHA256 $path
 if($LASTEXITCODE -ne 0){throw 'Authenticode signing failed.'}
 AssertMeridianSignature $path
}
if($UnsignedPreview) {
 if([IO.Path]::GetFileNameWithoutExtension($out) -notmatch '(?i)preview'){throw 'An unsigned output must include Preview in its filename.'}
} else {
 if($SigningThumbprint -notmatch '^[a-fA-F0-9]{40}$' -or !$SignTool -or !(Test-Path -LiteralPath $SignTool -PathType Leaf) -or
    !$TimestampUri -or !$TimestampUri.IsAbsoluteUri -or $TimestampUri.Scheme -ne 'https'){
  throw 'Release packaging requires SignTool, the trusted signing certificate thumbprint, and an HTTPS RFC 3161 timestamp service. Use -UnsignedPreview only for local testing.'
 }
 foreach($publisherFile in 'Meridian.Shell.exe','Meridian.Shell.dll','Meridian.Core.dll'){
   SignMeridianFile (Join-Path $app $publisherFile)
 }
}
function Escape([string]$s){[Security.SecurityElement]::Escape($s)}
function Key([string]$s){ [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($s.ToLowerInvariant()))).Substring(0,32) }
function GuidFor([string]$s){ ([guid]::ParseExact((Key ('Meridian MSI v1: '+$s)),'N')).ToString() }
function ReadInstallTree([string]$path,[string]$rel) {
 foreach($file in Get-ChildItem -LiteralPath $path -File | Sort-Object Name) {
  $name=$file.Name
  if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected file link: $name"}
  $part=$rel+$name
  $checked=if(!$rel){
   $name -eq 'Meridian.Shell.exe' -or
   $name -in @('Meridian.Shell.deps.json','Meridian.Shell.runtimeconfig.json','resources.pri') -or
   $name -match '^(Meridian\.|Microsoft\.|SQLitePCLRaw\.|WinRT\.|WebView2Loader\.|e_sqlite3\.).+\.dll$' -or
   $name -in @('WebView2Loader.dll','e_sqlite3.dll','App.xbf','MainWindow.xbf','SettingsWindow.xbf')
  }elseif($rel -like 'Assets\FileIcons\*'){$name -match '\.(svg|png|ico)$'}
  elseif($rel -like 'Assets\Fonts\*'){$name -match '\.(ttf|otf)$'}
  elseif($rel -like 'Assets\Logo\*'){$name -match '\.(png|ico)$'}
  elseif($rel -like 'runtimes\win-x64\*'){$name -match '\.dll$'}
  else{$false}
  if(!$checked){ continue }
  $k=Key $part
  $fid=if($part -eq 'Meridian.Shell.exe'){'MeridianExe'}else{"File_$k"}
  $safe=Escape $name; $src=Escape $file.FullName; $g=GuidFor $part
  "<Component Id=""Payload_$k"" Guid=""$g""><File Id=""$fid"" Name=""$safe"" Source=""$src"" /><RegistryValue Root=""HKCU"" Key=""Software\Meridian\Install\Components"" Name=""$k"" Type=""integer"" Value=""1"" KeyPath=""yes"" /></Component>"
 }
 $dirs=Get-ChildItem -LiteralPath $path -Directory | Sort-Object Name
 foreach($dir in $dirs){
  $part=$rel+$dir.Name+'\'
  if($dir.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected directory link: $($dir.Name)"}
  $allowed=$part -in @('Assets\','Assets\FileIcons\','Assets\Fonts\','Assets\Logo\','runtimes\','runtimes\win-x64\') -or
    $part -like 'Assets\FileIcons\*' -or $part -like 'runtimes\win-x64\*'
  if(!$allowed){continue}
  $k=Key $part; $g=GuidFor $part; $safe=Escape $dir.Name
  "<Directory Id=""Dir_$k"" Name=""$safe"">"
  ReadInstallTree $dir.FullName $part
  "<Component Id=""Folder_$k"" Guid=""$g""><RemoveFolder Id=""Cleanup_$k"" On=""uninstall"" /><RegistryValue Root=""HKCU"" Key=""Software\Meridian\Install\Folders"" Name=""$k"" Type=""integer"" Value=""1"" KeyPath=""yes"" /></Component></Directory>"
 }
}
$tree=(ReadInstallTree $app '') -join [Environment]::NewLine
$license=Escape ((Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'INTER-LICENSE.txt')).Path)
$tree += @"
<Component Id="InterLicense" Guid="270F0331-B04D-4523-9FD5-70577B356419">
 <File Id="InterLicenseFile" Name="INTER-LICENSE.txt" Source="$license" />
 <RegistryValue Root="HKCU" Key="Software\Meridian\Install\Components" Name="InterLicense" Type="integer" Value="1" KeyPath="yes" />
</Component>
"@
$icon=Escape (Join-Path $app 'Assets\Logo\Meridian.ico')
$webFileAssociations = [ordered]@{
 '.pdf' = 'Meridian.Pdf'
 '.htm' = 'Meridian.Html'
 '.html' = 'Meridian.Html'
 '.shtml' = 'Meridian.Html'
 '.xht' = 'Meridian.Html'
 '.xhtml' = 'Meridian.Html'
}
# Advertise candidates to Settings and Open with; never set UserChoice or
# overwrite the default value of another application's extension class.
$webFileRegistration = foreach($extension in $webFileAssociations.Keys) {
  $progId = $webFileAssociations[$extension]
  "            <RegistryValue Root=""HKCU"" Key=""Software\Clients\StartMenuInternet\Meridian\Capabilities\FileAssociations"" Name=""$extension"" Type=""string"" Value=""$progId"" />"
  "            <RegistryValue Root=""HKCU"" Key=""Software\Classes\$extension\OpenWithProgids"" Name=""$progId"" Type=""string"" Value="""" />"
}
$wxs=@"
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
  <Package Name="Meridian" Manufacturer="Anov Byju" Version="$Version" Scope="perUser" UpgradeCode="758EC501-657C-4C76-9F9B-58537ABA1640">
    <MajorUpgrade AllowSameVersionUpgrades="yes" DowngradeErrorMessage="A newer Meridian installer has already been used on this PC." />
    <MediaTemplate EmbedCab="yes" CompressionLevel="medium" />
    <Icon Id="MeridianIcon" SourceFile="$icon" />
    <Property Id="ARPPRODUCTICON" Value="MeridianIcon" />
    <Property Id="ARPHELPLINK" Value="https://github.com/AnovByju/Meridian" />
    <Property Id="INSTALLFOLDER" Secure="yes">
      <RegistrySearch Id="ReadPreviousLocation" Root="HKCU" Key="Software\Meridian\Install" Name="Location" Type="raw" />
    </Property>
    <Property Id="MERIDIANPROGRAMMENU" Secure="yes">
      <RegistrySearch Id="ReadPreviousMenu" Root="HKCU" Key="Software\Meridian\Install" Name="MenuLocation" Type="raw" />
    </Property>
    <Property Id="MERIDIAN_OS_BUILD" Secure="yes">
      <RegistrySearch Id="ReadWindowsBuild" Root="HKLM" Key="SOFTWARE\Microsoft\Windows NT\CurrentVersion" Name="CurrentBuildNumber" Type="raw" Bitness="always64" />
    </Property>
    <Launch Condition="Installed OR (VersionNT64 AND MERIDIAN_OS_BUILD &gt;= 19041)" Message="Meridian requires Windows 10 version 2004 or later on x64." />
    <StandardDirectory Id="LocalAppDataFolder">
      <Directory Id="MeridianProgramsRoot" Name="Programs">
        <Directory Id="INSTALLFOLDER" Name="Meridian">
          <Component Id="InstallLocation" Guid="1893D18A-F707-4FEB-8D9F-DDE3E254B9D1">
            <RemoveFolder Id="RemoveInstallFolder" On="uninstall" />
            <RegistryValue Root="HKCU" Key="Software\Meridian\Install" Name="Location" Type="string" Value="[INSTALLFOLDER]" KeyPath="yes" />
          </Component>
          <Component Id="DefaultBrowserRegistration" Guid="C5C3D6FC-D4AC-47BA-917B-43C9381FF48B">
            <RegistryValue Root="HKCU" Key="Software\RegisteredApplications" Name="Meridian" Type="string"
                           Value="Software\Clients\StartMenuInternet\Meridian\Capabilities" KeyPath="yes" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian" Type="string" Value="Meridian" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\shell\open\command" Type="string" Value="&quot;[#MeridianExe]&quot;" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\Capabilities" Name="ApplicationName" Type="string" Value="Meridian" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\Capabilities" Name="ApplicationDescription" Type="string" Value="Open web links, HTML documents, and PDF files in Meridian." />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\Capabilities" Name="ApplicationIcon" Type="string" Value="&quot;[#MeridianExe]&quot;,0" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\Capabilities\URLAssociations" Name="http" Type="string" Value="Meridian.Url" />
            <RegistryValue Root="HKCU" Key="Software\Clients\StartMenuInternet\Meridian\Capabilities\URLAssociations" Name="https" Type="string" Value="Meridian.Url" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Url" Type="string" Value="Meridian web link" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Url" Name="URL Protocol" Type="string" Value="" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Url\DefaultIcon" Type="string" Value="&quot;[#MeridianExe]&quot;,0" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Url\shell\open\command" Type="string" Value="&quot;[#MeridianExe]&quot; &quot;%1&quot;" />
          </Component>
          <Component Id="FileAssociationRegistration" Guid="CF55E938-7A82-4EF0-8AD6-ED0929DDEFA5">
            $($webFileRegistration -join [Environment]::NewLine)
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Html" Type="string" Value="Meridian HTML document" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Html\DefaultIcon" Type="string" Value="&quot;[#MeridianExe]&quot;,0" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Html\shell\open\command" Type="string" Value="&quot;[#MeridianExe]&quot; &quot;%1&quot;" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Pdf" Type="string" Value="Meridian PDF document" KeyPath="yes" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Pdf\DefaultIcon" Type="string" Value="&quot;[#MeridianExe]&quot;,0" />
            <RegistryValue Root="HKCU" Key="Software\Classes\Meridian.Pdf\shell\open\command" Type="string" Value="&quot;[#MeridianExe]&quot; &quot;%1&quot;" />
          </Component>
          $tree
        </Directory>
      </Directory>
    </StandardDirectory>
    <StandardDirectory Id="ProgramMenuFolder">
      <Directory Id="MERIDIANPROGRAMMENU" Name="Meridian">
        <Component Id="StartMenu" Guid="8624EC24-EDD7-4B3B-9AF8-4690C9271211">
          <Shortcut Id="LaunchMeridian" Name="Meridian" Target="[#MeridianExe]" WorkingDirectory="INSTALLFOLDER" Icon="MeridianIcon" />
          <RemoveFolder Id="RemoveMeridianMenu" On="uninstall" />
          <RegistryValue Root="HKCU" Key="Software\Meridian\Install" Name="MenuLocation" Type="string" Value="[MERIDIANPROGRAMMENU]" KeyPath="yes" />
        </Component>
      </Directory>
    </StandardDirectory>
    <Feature Id="Main" Title="Meridian" Level="1">
      <ComponentRef Id="InstallLocation" />
      <ComponentRef Id="StartMenu" />
      <ComponentRef Id="DefaultBrowserRegistration" />
      <ComponentRef Id="FileAssociationRegistration" />
      $([regex]::Matches($tree,'<Component Id="([^"]+)"') | ForEach-Object {'<ComponentRef Id="'+$_.Groups[1].Value+'" />'})
    </Feature>
  </Package>
</Wix>
"@
$source=[IO.Path]::ChangeExtension($out,'.generated.wxs')
[IO.File]::WriteAllText($source,$wxs,[Text.UTF8Encoding]::new($false))
$env:DOTNET_ROLL_FORWARD='Major'
$stage=if($UnsignedPreview){$out}else{Join-Path ([IO.Path]::GetDirectoryName($out)) ('.meridian-signing-'+[guid]::NewGuid().ToString('N')+'.msi')}
try {
 & $Wix build -arch x64 -out $stage $source
 if($LASTEXITCODE -ne 0){throw 'WiX failed to build the installer.'}
 if(!$UnsignedPreview) {
  SignMeridianFile $stage
  [IO.File]::Move($stage, $out)
 }
 Get-FileHash -LiteralPath $out -Algorithm SHA256
} finally {
 if(!$UnsignedPreview -and (Test-Path -LiteralPath $stage -PathType Leaf)){Remove-Item -LiteralPath $stage}
}