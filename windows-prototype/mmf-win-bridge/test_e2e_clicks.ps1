# test_e2e_clicks.ps1 -- genuine calibrated SendInput E2E for the MmfWinBridge WebView2 UI.
# ZERO InvokePattern. All 5 clicks are real PerMonitorV2-DPI-aware absolute mouse clicks.
$ErrorActionPreference = 'Stop'
$LOG = 'C:\mmf-win-proto\e2e_5clicks.log'
$CFG = Join-Path $env:APPDATA 'MacMouseFix\config.ini'
if (Test-Path $LOG) { Remove-Item $LOG -Force }
function L([string]$m){ $line = ('[{0:HH:mm:ss.fff}] {1}' -f (Get-Date), $m); Add-Content -Path $LOG -Value $line; Write-Host $line }
function CfgText(){ if (Test-Path $CFG) { return (Get-Content $CFG -Raw) } return '' }
function GlobalVal([string]$key){ $t = CfgText; $g = ($t -split '\[app:')[0]; foreach($ln in ($g -split "`r?`n")){ if($ln -match ('^{0}=(.*)$' -f [regex]::Escape($key))){ return $Matches[1].Trim() } } return $null }
function NotepadCount(){ $t = CfgText; return ([regex]::Matches($t,'ProcessName=notepad\.exe')).Count }
# NOTE: parens around (CfgText) are REQUIRED. 'CfgText -split ...' parses -split and the
# pattern as ARGUMENTS to the CfgText function (which ignores them and returns the whole
# file as one string), so the foreach saw one giant block and matched the first Mode= in
# the file (DefaultScrollMode=0). (CfgText) -split applies the -split operator correctly.
function NotepadMode(){ $t = (CfgText) -split '\[app:'; foreach($blk in $t){ if($blk -match 'ProcessName=notepad\.exe'){ if($blk -match 'Mode=(\d+)'){ return [int]$Matches[1] } } } return -1 }
# The WebView2 -> host -> config.ini write is async (sendConfig posts a web message;
# the host serializes to disk a moment later). A single immediate read can race ahead
# of that write, so poll the condition for up to ~4s. The REQUIRED value is unchanged;
# this only waits for the genuine click's effect to reach disk instead of asserting early.
function WaitForCond([ScriptBlock]$cond, [int]$timeoutMs=4000){ $deadline=(Get-Date).AddMilliseconds($timeoutMs); do { if(& $cond){ return $true }; Start-Sleep -Milliseconds 150 } while((Get-Date) -lt $deadline); return $false }

Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace E2E -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
[DllImport("user32.dll")] public static extern IntPtr FindWindow(string c, string w);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int n);
[DllImport("user32.dll", SetLastError=true)] public static extern uint SendInput(uint n, INPUT[] p, int cb);
[StructLayout(LayoutKind.Sequential)] public struct POINT { public int x; public int y; }
[StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
[StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public MOUSEINPUT mi; }
'@

$MOVE=0x0001; $ABS=0x8000; $VDESK=0x4000; $LDOWN=0x0002; $LUP=0x0004
[E2E.Win]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
Start-Sleep -Milliseconds 300

$VX = [E2E.Win]::GetSystemMetrics(76); $VY = [E2E.Win]::GetSystemMetrics(77)
$VW = [E2E.Win]::GetSystemMetrics(78); $VH = [E2E.Win]::GetSystemMetrics(79)
L ("VIRTUAL_DESK origin=({0},{1}) size=({2}x{3})" -f $VX,$VY,$VW,$VH)

$INSZ=[Runtime.InteropServices.Marshal]::SizeOf([type]('E2E.Win+INPUT'))
function MakeInput([int]$dx,[int]$dy,[uint32]$flags){
  # Build MOUSEINPUT whole then assign to INPUT.mi: per-field nested struct
  # assignment ($i.mi.dx=..) mutates a value-type COPY in PowerShell and never
  # reaches the sent struct, so assemble the inner struct and set it as a unit.
  $mi = New-Object E2E.Win+MOUSEINPUT
  $mi.dx=$dx; $mi.dy=$dy; $mi.mouseData=0; $mi.dwFlags=$flags; $mi.time=0; $mi.dwExtraInfo=[IntPtr]::Zero
  $i = New-Object E2E.Win+INPUT; $i.type=0; $i.mi=$mi
  return $i
}
function SendOne($inp){ [E2E.Win]::SendInput(1,[E2E.Win+INPUT[]]@($inp),$INSZ) | Out-Null }
function SendMove([int]$nx,[int]$ny){ SendOne (MakeInput $nx $ny ([uint32]($MOVE -bor $ABS -bor $VDESK))); Start-Sleep -Milliseconds 40 }
function ProbePixel([int]$nx,[int]$ny){ SendMove $nx $ny; Start-Sleep -Milliseconds 40; $p = New-Object E2E.Win+POINT; [E2E.Win]::GetCursorPos([ref]$p) | Out-Null; return $p }

# ---- 2-point linear calibration: pixel = a*norm + b, invert to norm = (pixel-b)/a ----
$p1 = ProbePixel 16384 16384
$p2 = ProbePixel 49152 49152
$ax = ($p2.x - $p1.x) / (49152 - 16384); $bx = $p1.x - $ax*16384
$ay = ($p2.y - $p1.y) / (49152 - 16384); $by = $p1.y - $ay*16384
L ("CALIB probe1 norm(16384,16384)->px({0},{1}) probe2 norm(49152,49152)->px({2},{3})" -f $p1.x,$p1.y,$p2.x,$p2.y)
function PxToNorm([int]$px,[int]$py){ $nx=[int][math]::Round(($px-$bx)/$ax); $ny=[int][math]::Round(($py-$by)/$ay); return ,@($nx,$ny) }

function MoveAndClick([int]$x,[int]$y){
  $n = PxToNorm $x $y; SendMove $n[0] $n[1]; Start-Sleep -Milliseconds 60
  $cur = New-Object E2E.Win+POINT; [E2E.Win]::GetCursorPos([ref]$cur) | Out-Null
  $dx=[math]::Abs($cur.x-$x); $dy=[math]::Abs($cur.y-$y)
  L ("TARGET=({0},{1}) ACTUAL=({2},{3}) err=({4},{5})" -f $x,$y,$cur.x,$cur.y,$dx,$dy)
  if ($dx -gt 3 -or $dy -gt 3) { throw ("CALIBRATION ASSERT FAILED: err=({0},{1}) > 3px" -f $dx,$dy) }
  SendOne (MakeInput 0 0 ([uint32]$LDOWN)); Start-Sleep -Milliseconds 40
  SendOne (MakeInput 0 0 ([uint32]$LUP)); Start-Sleep -Milliseconds 350
}

# ---- UIA: used ONLY to read control names + bounding rectangles (NO InvokePattern) ----
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AUTO = [System.Windows.Automation.AutomationElement]
$root = $AUTO::RootElement
$nameCond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Mac Mouse Fix'
$appEl = $null
for ($i=0; $i -lt 20 -and $appEl -eq $null; $i++){ $appEl = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $nameCond); if($appEl -eq $null){ Start-Sleep -Milliseconds 500 } }
if ($appEl -eq $null) { L 'FATAL: Mac Mouse Fix window not found via UIA'; Add-Content $LOG 'E2E_DONE'; exit 1 }
$hwnd = [IntPtr]$appEl.Current.NativeWindowHandle
L ("APP_WINDOW found hwnd={0} visible={1}" -f $hwnd, ([E2E.Win]::IsWindowVisible($hwnd)))

function CountInteractive(){
  $types = @([System.Windows.Automation.ControlType]::Button,[System.Windows.Automation.ControlType]::CheckBox,[System.Windows.Automation.ControlType]::Edit)
  $total=0
  foreach($t in $types){ $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), $t; $found=$appEl.FindAll([System.Windows.Automation.TreeScope]::Descendants,$c); $total += $found.Count }
  return $total
}
# Chromium exposes aria-label on the interactive control AND can surface a visible
# text node with the same text (e.g. the "Reverse Direction" row heading is a
# ControlType.Text, while the real toggle is a CheckBox with the same name). Clicking
# the Text node does nothing, so match the INTERACTIVE control (Button/CheckBox/Edit)
# by name first, and only fall back to any-named element when no interactive one exists.
function FindByName([string]$name){
  $nameProp = [System.Windows.Automation.AutomationElement]::NameProperty
  $ctProp = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
  $nameCond = New-Object System.Windows.Automation.PropertyCondition $nameProp, $name
  foreach($t in @([System.Windows.Automation.ControlType]::CheckBox,[System.Windows.Automation.ControlType]::Button,[System.Windows.Automation.ControlType]::Edit)){
    $ctCond = New-Object System.Windows.Automation.PropertyCondition $ctProp, $t
    $and = New-Object System.Windows.Automation.AndCondition $nameCond, $ctCond
    $hit = $appEl.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $and)
    if($hit -ne $null){ return $hit }
  }
  return $appEl.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
}
# Styled checkboxes collapse the native <input> to 0x0 (opacity:0;width:0;height:0),
# so its UIA BoundingRectangle is degenerate and its center is NOT the visible toggle.
# When the matched element's rect is too small to click, walk up to the nearest
# ancestor (the <label> wrapping track+knob) that has a real clickable rect.
function CenterOf($el){
  $r = $el.Current.BoundingRectangle
  if (-not $r.IsEmpty -and $r.Width -ge 4 -and $r.Height -ge 4){ return ,@([int]($r.X + $r.Width/2), [int]($r.Y + $r.Height/2)) }
  $walker=[System.Windows.Automation.TreeWalker]::ControlViewWalker
  $p=$walker.GetParent($el)
  for($d=0; $d -lt 5 -and $p -ne $null; $d++){
    $pr=$p.Current.BoundingRectangle
    if (-not $pr.IsEmpty -and $pr.Width -ge 4 -and $pr.Height -ge 4){ L ("  (degenerate rect; using ancestor rect W={0} H={1})" -f $pr.Width,$pr.Height); return ,@([int]($pr.X + $pr.Width/2), [int]($pr.Y + $pr.Height/2)) }
    $p=$walker.GetParent($p)
  }
  return ,@([int]($r.X + $r.Width/2), [int]($r.Y + $r.Height/2))
}
function ClickName([string]$name){
  $el = $null
  for($i=0;$i -lt 20 -and $el -eq $null;$i++){ $el = FindByName $name; if($el -eq $null){ Start-Sleep -Milliseconds 300 } }
  if ($el -eq $null){ throw ("ELEMENT NOT FOUND: '{0}'" -f $name) }
  $ctr = CenterOf $el; L ("CLICK '{0}' center=({1},{2})" -f $name,$ctr[0],$ctr[1]); MoveAndClick $ctr[0] $ctr[1]
}

[E2E.Win]::SetForegroundWindow($hwnd) | Out-Null; Start-Sleep -Milliseconds 400
$uiaCount = CountInteractive
L ("UIA_INTERACTIVE_CONTROLS(Button+CheckBox+Edit)=" + $uiaCount)
if ($uiaCount -lt 5){ L 'FATAL: force-renderer-accessibility did not expose DOM (count<5)'; Add-Content $LOG 'E2E_DONE'; exit 1 }

# Ensure on Scrolling tab
$scr = FindByName 'Scrolling'
if ($scr -ne $null){ ClickName 'Scrolling' }

# ========================= 5 REAL CLICKS =========================
# --- CLICK 1: Toggle appearance (DarkMode true->false->true) ---
$b = GlobalVal 'DarkMode'; L ("CLICK1 BEFORE DarkMode=" + $b)
ClickName 'Toggle appearance'; Start-Sleep -Milliseconds 500; $m = GlobalVal 'DarkMode'; L ("CLICK1 MID   DarkMode=" + $m)
ClickName 'Toggle appearance'; Start-Sleep -Milliseconds 500; $a = GlobalVal 'DarkMode'; L ("CLICK1 AFTER DarkMode=" + $a)
if (-not ($b -eq 'true' -and $m -eq 'false' -and $a -eq 'true')){ throw 'CLICK1 ASSERT FAILED (DarkMode true->false->true)' }
L 'CLICK1 PASS'

# --- CLICK 2: Reverse Direction (InvertScroll flip and flip back) ---
$b = GlobalVal 'InvertScroll'; L ("CLICK2 BEFORE InvertScroll=" + $b)
ClickName 'Reverse Direction'; Start-Sleep -Milliseconds 500; $m = GlobalVal 'InvertScroll'; L ("CLICK2 MID   InvertScroll=" + $m)
if ($m -eq $b){ throw 'CLICK2 ASSERT FAILED (InvertScroll did not flip)' }
ClickName 'Reverse Direction'; Start-Sleep -Milliseconds 500; $a = GlobalVal 'InvertScroll'; L ("CLICK2 AFTER InvertScroll=" + $a)
if ($a -ne $b){ throw 'CLICK2 ASSERT FAILED (InvertScroll did not flip back)' }
L 'CLICK2 PASS'

# --- CLICK 3: Buttons tab -> UIA finds Forward/Back zones ---
ClickName 'Buttons'; Start-Sleep -Milliseconds 600
$fwd = FindByName 'Forward Button'; $back = FindByName 'Back Button'; $cap = FindByName 'Capture a Button'
L ("CLICK3 Buttons tab: ForwardButton={0} BackButton={1} CaptureDropzone={2}" -f ($fwd -ne $null),($back -ne $null),($cap -ne $null))
if ($fwd -eq $null -or $back -eq $null){ throw 'CLICK3 ASSERT FAILED (Forward/Back button zones not exposed)' }
L 'CLICK3 PASS'

# --- CLICK 4: Apps tab full CRUD on notepad.exe ---
ClickName 'Apps'; Start-Sleep -Milliseconds 600
$preCount = NotepadCount; L ("CLICK4 BEFORE notepad.exe count=" + $preCount)
ClickName 'App process name'; Start-Sleep -Milliseconds 300
[System.Windows.Forms.SendKeys]::SendWait('notepad.exe'); Start-Sleep -Milliseconds 400
ClickName 'Add App'
$addOk = WaitForCond { (NotepadCount) -eq ($preCount + 1) } 12000
$postAdd = NotepadCount; $addMode = NotepadMode; L ("CLICK4 ADD notepad.exe count=" + $postAdd + " mode=" + $addMode)
if (-not $addOk -or $postAdd -ne ($preCount + 1)){ throw 'CLICK4 ASSERT FAILED (notepad.exe not added to config.ini)' }
# Let the Add round-trip (web sendConfig -> host save -> host 'state' push -> renderAll)
# fully settle before the mode click. During renderAll the web UI sets sending=true and
# a sendConfig() fired in that window is dropped by the sending guard, which silently
# loses the mode change. A short settle guarantees the click lands after the render.
Start-Sleep -Milliseconds 1500
# flip mode on the notepad.exe card: default rule mode=0(Ptp); click System Native -> Mode=2.
# The mode buttons ('System Native' etc.) are identical across EVERY app card, so a
# global name match would hit the first card (rust-explorer.exe). Scope the search to
# the notepad.exe card subtree: find the unique 'Remove notepad.exe' button, walk up
# to its card container, then find 'System Native' only within that container.
# The ControlView tree collapses the per-card <div> wrappers, so walking up from the
# delete button lands on the shared app-list container whose first 'System Native'
# descendant is the OTHER card (rust-explorer.exe). Instead, enumerate every
# 'System Native' button and pick the one on the same row as the unique
# 'Remove notepad.exe' button (closest vertical center), which is notepad.exe's card.
$delEl = FindByName 'Remove notepad.exe'
if ($delEl -eq $null){ throw 'CLICK4 ASSERT FAILED (notepad.exe card / Remove button not found)' }
$delRect = $delEl.Current.BoundingRectangle; $delY = $delRect.Y + $delRect.Height/2
$snCond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty),'System Native'
$snAll = $appEl.FindAll([System.Windows.Automation.TreeScope]::Descendants,$snCond)
L ("CLICK4 found " + $snAll.Count + " 'System Native' buttons; notepad row Y=" + [int]$delY)
$modeBtn=$null; $best=[double]::MaxValue
for($si=0; $si -lt $snAll.Count; $si++){ $cand=$snAll.Item($si); $cr=$cand.Current.BoundingRectangle; $cy=$cr.Y + $cr.Height/2; $dist=[math]::Abs($cy-$delY); if($dist -lt $best){ $best=$dist; $modeBtn=$cand } }
if ($modeBtn -eq $null){ throw 'CLICK4 ASSERT FAILED (System Native button not found in notepad.exe card)' }
$mc = CenterOf $modeBtn; L ("CLICK 'System Native' (notepad.exe card) center=({0},{1})" -f $mc[0],$mc[1]); MoveAndClick $mc[0] $mc[1]
$modeOk = WaitForCond { (NotepadMode) -eq 2 } 12000
$modeAfter = NotepadMode; L ("CLICK4 MODE after System Native click: Mode=" + $modeAfter)
if (-not $modeOk -or $modeAfter -ne 2){ throw 'CLICK4 ASSERT FAILED (mode did not update to Native=2)' }
Start-Sleep -Milliseconds 1500
ClickName 'Remove notepad.exe'
$delOk = WaitForCond { (NotepadCount) -eq $preCount } 12000
$postDel = NotepadCount; L ("CLICK4 REMOVE notepad.exe count=" + $postDel)
if (-not $delOk -or $postDel -ne $preCount){ throw 'CLICK4 ASSERT FAILED (notepad.exe not removed)' }
L 'CLICK4 PASS'

# --- CLICK 5: Close to tray + no-args single-instance reopen (same PID) ---
$procBefore = @(Get-Process -Name MmfWinBridge -ErrorAction SilentlyContinue)
$pidBefore = if($procBefore.Count -ge 1){ $procBefore[0].Id } else { 0 }
L ("CLICK5 BEFORE MmfWinBridge COUNT=" + $procBefore.Count + " PID=" + $pidBefore + " visible=" + ([E2E.Win]::IsWindowVisible($hwnd)))
ClickName 'Close to tray'; Start-Sleep -Milliseconds 1200
$vis = [E2E.Win]::IsWindowVisible($hwnd)
$procMid = @(Get-Process -Name MmfWinBridge -ErrorAction SilentlyContinue)
L ("CLICK5 AFTER-CLOSE visible=" + $vis + " COUNT=" + $procMid.Count)
if ($vis -ne $false){ throw 'CLICK5 ASSERT FAILED (window still visible after Close to tray)' }
if ($procMid.Count -ne 1){ throw 'CLICK5 ASSERT FAILED (MmfWinBridge COUNT != 1 after close)' }
$exe = $procMid[0].Path; L ("CLICK5 relaunching NO-ARGS: " + $exe)
Start-Process -FilePath $exe; Start-Sleep -Seconds 2
$procAfter = @(Get-Process -Name MmfWinBridge -ErrorAction SilentlyContinue)
$pidAfter = if($procAfter.Count -ge 1){ $procAfter[0].Id } else { 0 }
$visAfter = [E2E.Win]::IsWindowVisible($hwnd)
$resp = if($procAfter.Count -ge 1){ $procAfter[0].Responding } else { $false }
L ("CLICK5 AFTER-REOPEN COUNT=" + $procAfter.Count + " PID=" + $pidAfter + " visible=" + $visAfter + " Responding=" + $resp)
if ($procAfter.Count -ne 1){ throw 'CLICK5 ASSERT FAILED (single-instance broken: COUNT != 1)' }
if ($pidAfter -ne $pidBefore){ throw 'CLICK5 ASSERT FAILED (PID changed: not same instance)' }
if ($visAfter -ne $true){ throw 'CLICK5 ASSERT FAILED (window not reopened)' }
if (-not $resp){ throw 'CLICK5 ASSERT FAILED (process not Responding)' }
L 'CLICK5 PASS'

# --- Leave the app cleanly on Dark Mode / Scrolling ---
[E2E.Win]::SetForegroundWindow($hwnd) | Out-Null; Start-Sleep -Milliseconds 400
ClickName 'Scrolling'; Start-Sleep -Milliseconds 400
$finalDark = GlobalVal 'DarkMode'; $finalNote = NotepadCount
L ("FINAL DarkMode=" + $finalDark + " notepad.exe_count=" + $finalNote)
L 'ALL 5 CLICKS PASS'
Add-Content -Path $LOG -Value 'E2E_DONE'
Write-Host 'E2E_DONE'
