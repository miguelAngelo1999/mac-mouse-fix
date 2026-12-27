$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference    = 'SilentlyContinue'
$log  = 'C:\mmf-win-proto\e2e_log.txt'
$shot = 'C:\mmf-win-proto\shots'
$live = 'C:\mmf-win-proto\bridge_live.log'
$cfg  = 'C:\Users\lux\AppData\Roaming\MacMouseFix\config.ini'
if (-not (Test-Path $shot)) { New-Item -ItemType Directory -Force -Path $shot | Out-Null }
'' | Out-File $log -Encoding utf8
function M($s){ ("[{0:HH:mm:ss.fff}] {1}" -f (Get-Date),$s) | Out-File $log -Append -Encoding utf8 }

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;using System.Runtime.InteropServices;using System.Text;
public class N {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public MI mi; }
  [StructLayout(LayoutKind.Sequential)] public struct MI { public int dx,dy; public uint mouseData,dwFlags,time; public IntPtr ex; }
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] p, int sz);
}
'@
[N]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null  # PER_MONITOR_AWARE_V2
$HWHEEL=0x1000; $LDOWN=0x02; $LUP=0x04
$AE=[Windows.Automation.AutomationElement]; $TS=[Windows.Automation.TreeScope]::Descendants
$INV=[Windows.Automation.InvokePattern]

function Find-Mmf {
  $script:__h=[IntPtr]::Zero
  $cb=[N+EnumProc]{ param($w,$l)
    if([N]::IsWindowVisible($w)){ $n=[N]::GetWindowTextLength($w)
      if($n -gt 0){ $sb=New-Object Text.StringBuilder ($n+1); [N]::GetWindowText($w,$sb,$sb.Capacity)|Out-Null
        if($sb.ToString() -eq 'Mac Mouse Fix'){ $script:__h=$w } } } ; return $true }
  [N]::EnumWindows($cb,[IntPtr]::Zero)|Out-Null; return $script:__h
}
function Rect($h){ $r=New-Object N+RECT; [N]::GetWindowRect($h,[ref]$r)|Out-Null; return $r }
function Shot($h,$name){
  # Capture the window rect, clamped to the primary screen so an off-screen or
  # implausibly large rect can never produce an empty bitmap.
  $scr=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $r=Rect $h; $L=$r.L; $T=$r.T; $w=$r.R-$r.L; $ht=$r.B-$r.T
  if($w -lt 50 -or $ht -lt 50 -or $w -gt $scr.Width -or $ht -gt $scr.Height -or $L -lt $scr.X -or $T -lt $scr.Y){
    $L=$scr.X; $T=$scr.Y; $w=$scr.Width; $ht=$scr.Height
  }
  if($L+$w -gt $scr.X+$scr.Width){ $w=$scr.X+$scr.Width-$L }
  if($T+$ht -gt $scr.Y+$scr.Height){ $ht=$scr.Y+$scr.Height-$T }
  $bmp=New-Object System.Drawing.Bitmap $w,$ht
  $g=[System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($L,$T,0,0,(New-Object System.Drawing.Size($w,$ht)))
  $g.Dispose()
  $p=Join-Path $shot $name; $bmp.Save($p,[System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  M "SHOT $name ($w x $ht) @ $L,$T"
}
function Click($x,$y){
  [N]::SetCursorPos($x,$y)|Out-Null; Start-Sleep -Milliseconds 140
  $d=New-Object N+INPUT; $d.type=0; $d.mi.dwFlags=$LDOWN
  $u=New-Object N+INPUT; $u.type=0; $u.mi.dwFlags=$LUP
  $sz=[Runtime.InteropServices.Marshal]::SizeOf([type]([N+INPUT]))
  [N]::SendInput(2,[N+INPUT[]]@($d,$u),$sz)|Out-Null
}
function Elem($h,$name){
  $root=$AE::FromHandle($h)
  $c=New-Object Windows.Automation.PropertyCondition ($AE::NameProperty),$name
  return $root.FindFirst($TS,$c)
}
function Tap($h,$name){
  $root=$AE::FromHandle($h)
  $c=New-Object Windows.Automation.PropertyCondition ($AE::NameProperty),$name
  $matches=$root.FindAll($TS,$c)
  if($matches.Count -eq 0){ M "MISS '$name' (not found)"; return $false }
  # Prefer an element that exposes InvokePattern (role=button / native button).
  $e=$null
  foreach($m in $matches){ $o=$null; if($m.TryGetCurrentPattern($INV::Pattern,[ref]$o)){ $e=$m; break } }
  if($e){ ($e.GetCurrentPattern($INV::Pattern)).Invoke(); M "INVOKE '$name'"; return $true }
  $e=$matches[0]
  try { $cp=$e.GetClickablePoint(); Click ([int]$cp.X) ([int]$cp.Y); M "CLICK '$name' @ $([int]$cp.X),$([int]$cp.Y)"; return $true }
  catch { $r=$e.Current.BoundingRectangle; $x=[int]($r.X+$r.Width/2); $y=[int]($r.Y+$r.Height/2); Click $x $y; M "CLICKRECT '$name' @ $x,$y"; return $true }
}
function LiveCount(){ if(Test-Path $live){ (Get-Content $live).Count } else { 0 } }
function WaitEl($h,$name,$timeoutMs){
  $deadline=(Get-Date).AddMilliseconds($timeoutMs)
  do { $e=Elem $h $name; if($e){ return $true }; Start-Sleep -Milliseconds 400 } while((Get-Date) -lt $deadline)
  return $false
}

function CloseNag {
  # The Windows 'Activation settings' nag can pop over the app in an unactivated
  # VM. Invoke Close on it so it never pollutes a screenshot.
  $root=$AE::RootElement
  $wins=$root.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.Condition]::TrueCondition)
  foreach($w in $wins){ if($w.Current.Name -match 'Activation|Activate'){ $c=New-Object Windows.Automation.PropertyCondition ($AE::NameProperty),'Close'; $b=$w.FindFirst($TS,$c); if($b){ try{ $b.GetCurrentPattern($INV::Pattern).Invoke(); M 'closed activation nag' }catch{} } } }
}

M 'E2E START'
CloseNag
$h=Find-Mmf
if($h -eq [IntPtr]::Zero){ M 'FATAL no window'; exit 2 }
M "WINDOW hwnd=$h"
[N]::ShowWindow($h,1)|Out-Null; [N]::SetForegroundWindow($h)|Out-Null; Start-Sleep -Milliseconds 900
# Wait for the WebView2 UI Automation tree to populate before interacting.
$ready=WaitEl $h 'Scrolling' 15000
M "UIA ready=$ready"

# Test A - Scrolling (dark)
Shot $h 'mmf_wv2_1_scrolling.png'

# Test B - Buttons + live capture
Tap $h 'Buttons' | Out-Null
WaitEl $h 'Capture a Button' 6000 | Out-Null; Start-Sleep -Milliseconds 500
Shot $h 'mmf_wv2_2_buttons.png'
$before=LiveCount
Tap $h 'Capture a Button' | Out-Null; Start-Sleep -Milliseconds 700
$d=New-Object N+INPUT; $d.type=0; $d.mi.dwFlags=$HWHEEL; $d.mi.mouseData=120
[N]::SendInput(1,[N+INPUT[]]@($d),[Runtime.InteropServices.Marshal]::SizeOf([type]([N+INPUT])))|Out-Null
M 'INJECT HWHEEL +120 (Tilt Wheel Right)'
Start-Sleep -Milliseconds 1600
Shot $h 'mmf_wv2_3_buttons_captured.png'
$newlines = if(Test-Path $live){ @(Get-Content $live | Select-Object -Skip $before) } else { @() }
$armed = $newlines | Select-String -Pattern 'Capture: armed'
$consumed = $newlines | Select-String -Pattern 'Capture: consumed'
if($armed){ M "PASS capture armed: $($armed[-1].Line.Trim())" } else { M 'WARN capture: no Capture: armed line' }
if($consumed){ M "PASS capture consumed: $($consumed[-1].Line.Trim())" } else { M 'FAIL capture: no Capture: consumed line' }
$cfgTxt = if(Test-Path $cfg){ Get-Content $cfg -Raw } else { '' }
if($cfgTxt -match 'Tilt Wheel Right'){ M 'PASS persistence: Tilt Wheel Right in config.ini' } else { M 'FAIL persistence: Tilt Wheel Right missing' }

# Test C - Apps + General
Tap $h 'Apps' | Out-Null; Start-Sleep -Milliseconds 700
Shot $h 'mmf_wv2_4_apps.png'
Tap $h 'General' | Out-Null; Start-Sleep -Milliseconds 700
Shot $h 'mmf_wv2_5_general.png'

# Test D - Light mode then restore Dark + Scrolling
Tap $h 'Light' | Out-Null; Start-Sleep -Milliseconds 800
Shot $h 'mmf_wv2_6_light.png'
Tap $h 'Dark' | Out-Null; Start-Sleep -Milliseconds 500
Tap $h 'Scrolling' | Out-Null; Start-Sleep -Milliseconds 500
M 'RESTORED dark + scrolling'

# Test E - 30s zero-phantom soak
$soakStart=LiveCount; M "SOAK start lineCount=$soakStart"
Start-Sleep -Seconds 30
$soakNew = if(Test-Path $live){ @(Get-Content $live | Select-Object -Skip $soakStart) } else { @() }
$rawHid = @($soakNew | Select-String -Pattern 'RawInput HID|Raw HID 0x01').Count
$ptpEnd = @($soakNew | Select-String -Pattern 'PtpScroll session end').Count
$proc = @(Get-Process MmfWinBridge -ErrorAction SilentlyContinue)
$cnt=$proc.Count; $resp = if($cnt -ge 1){ $proc[0].Responding } else { $false }
M "SOAK newLines=$($soakNew.Count) rawHid=$rawHid ptpEnd=$ptpEnd mmfCount=$cnt responding=$resp"
if($rawHid -eq 0){ M 'PASS soak: 0 Raw HID 0x01' } else { M "FAIL soak: $rawHid Raw HID lines" }
if($ptpEnd -eq 0){ M 'PASS soak: 0 PtpScroll session end' } else { M "FAIL soak: $ptpEnd PtpScroll end lines" }
if($cnt -eq 1 -and $resp){ M 'PASS soak: MmfWinBridge COUNT=1 Responding=True' } else { M "FAIL soak: count=$cnt resp=$resp" }
M 'E2E DONE'
