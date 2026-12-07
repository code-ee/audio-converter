<#
.SYNOPSIS
    Automated desktop GUI checks for Audio Converter using Windows UI Automation and real mouse input.

.DESCRIPTION
    Launches the app (by default through the installed Start-menu shortcut), then drives the real window:
      1. Choose a file with the native Open dialog, check the details and proposed name, convert to FLAC.
      2. Drag a file from File Explorer onto the drop area (real mouse drag), convert to MP3.
      3. Drag two files at once (must be rejected without picking one).
      4. Select a non-audio file (friendly error, app stays usable).
      5. Convert a long recording, watch real progress, cancel; no output file or FFmpeg process remains.
      6. Resize the window to its minimum and a large size (screenshots saved).
      7. Close the window during a conversion, confirm "Yes"; the app exits and leaves no partial file.
    Moves the mouse during the drag-and-drop steps. Run with Windows PowerShell 5.1:
      powershell -ExecutionPolicy Bypass -File scripts\Test-Gui.ps1 [-ExePath <path>] [-UseShortcut]
#>
[CmdletBinding()]
param(
    [string]$ExePath = (Join-Path $env:LOCALAPPDATA 'Programs\Audio Converter\AudioConverter.exe'),
    [switch]$UseShortcut,
    [switch]$UseStartMenuSearch,
    [string]$WorkDir = (Join-Path $env:TEMP ("AudioConverterGuiTest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))),
    [string]$ScreenshotDir = (Join-Path $env:TEMP 'AudioConverterGuiTest-screenshots')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Threading;
public static class Input {
  [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; } // MOUSEINPUT is the largest union member
  [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  public static void SetText(IntPtr h, string text) { SendMessage(h, 0x000C, IntPtr.Zero, text); }
  public static void Click(IntPtr h) { PostMessage(h, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  static void Mouse(uint flags) { var i = new INPUT { type = 0, mi = new MOUSEINPUT { flags = flags } }; if (SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT))) != 1) throw new InvalidOperationException("SendInput failed: " + Marshal.GetLastWin32Error()); }
  public static void Drag(int x1, int y1, int x2, int y2) {
    SetCursorPos(x1, y1); Thread.Sleep(150); Mouse(0x0002); Thread.Sleep(200);
    for (int s = 1; s <= 40; s++) { SetCursorPos(x1 + (x2 - x1) * s / 40, y1 + (y2 - y1) * s / 40); Thread.Sleep(25); }
    Thread.Sleep(400); Mouse(0x0004); Thread.Sleep(200);
  }
}
"@

$UIA = [System.Windows.Automation.AutomationElement]
$Tree = [System.Windows.Automation.TreeScope]
$Cond = [System.Windows.Automation.PropertyCondition]
$results = New-Object System.Collections.Generic.List[object]


function Write-Result([string]$name, [bool]$ok, [string]$detail = '') {
    $results.Add([pscustomobject]@{ Check = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $detail })
    Write-Host ("[{0}] {1} {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $detail)
}

function Wait-Until([scriptblock]$condition, [int]$timeoutSec = 30, [string]$what = 'condition') {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        try { $v = & $condition; if ($v) { return $v } } catch { }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for $what"
}

function Find-ById($root, [string]$id) {
    $root.FindFirst($Tree::Descendants, (New-Object $Cond($UIA::AutomationIdProperty, $id)))
}

function Find-ByName($root, [string]$name) {
    $root.FindFirst($Tree::Descendants, (New-Object $Cond($UIA::NameProperty, $name)))
}

function Get-Text($root, [string]$id) {
    $e = Find-ById $root $id
    if ($e) { $e.Current.Name } else { $null }
}

function Invoke-Element($element) {
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Get-AppWindow([int]$processId) {
    Wait-Until {
        $UIA::RootElement.FindFirst($Tree::Children, (New-Object System.Windows.Automation.AndCondition(
            (New-Object $Cond($UIA::ProcessIdProperty, $processId)),
            (New-Object $Cond($UIA::AutomationIdProperty, 'MainWindow')))))
    } 30 'main window'
}

function Select-Format($window, [string]$label) {
    $combo = Find-ById $window 'FormatCombo'
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 300
    $item = Wait-Until { Find-ByName $combo $label } 5 "format item $label"
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Milliseconds 300
}

function Choose-FileWithDialog($window, [int]$processId, [string]$path) {
    $button = (Find-ById $window 'ChooseFileButton')
    if (-not $button -or $button.Current.IsOffscreen) { $button = Find-ById $window 'ChooseAnotherFileButton' }
    # WPF's InvokePattern is asynchronous, so the modal dialog does not block this call.
    Invoke-Element $button
    $dialog = Wait-Until {
        $window.FindFirst($Tree::Children, (New-Object $Cond($UIA::ClassNameProperty, '#32770')))
    } 15 'Open dialog'
    # The classic dialog controls are reached by window handle (they expose no UIA value/invoke patterns here).
    $edit = Wait-Until { Find-DialogControl $dialog '1148' 'Edit' } 10 'file name box'
    [Input]::SetText([IntPtr]$edit.Current.NativeWindowHandle, $path)
    $open = Find-DialogControl $dialog '1' 'Button'
    [Input]::Click([IntPtr]$open.Current.NativeWindowHandle)
    Wait-Until { -not $window.FindFirst($Tree::Children, (New-Object $Cond($UIA::ClassNameProperty, '#32770'))) } 10 'dialog to close' | Out-Null
}

function Find-DialogControl($dialog, [string]$id, [string]$className) {
    $dialog.FindFirst($Tree::Descendants, (New-Object System.Windows.Automation.AndCondition(
        (New-Object $Cond($UIA::AutomationIdProperty, $id)),
        (New-Object $Cond($UIA::ClassNameProperty, $className)))))
}

function Wait-Status($window, [string]$title, [int]$timeoutSec = 60) {
    Wait-Until { (Get-Text $window 'StatusTitle') -eq $title } $timeoutSec "status '$title' (now '$(Get-Text $window 'StatusTitle')')" | Out-Null
}

function Save-Screenshot($window, [string]$name) {
    $r = $window.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    # PrintWindow renders only this window, never whatever else is on screen.
    $hdc = $g.GetHdc(); [Input]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc)
    $path = Join-Path $ScreenshotDir "$name.png"
    $bmp.Save($path); $g.Dispose(); $bmp.Dispose()
    return $path
}

function Start-App {
    if ($UseStartMenuSearch) {
        # Press Windows key, type the app name, press Enter — exactly what a user does.
        $before = @(Get-Process AudioConverter -ErrorAction SilentlyContinue | ForEach-Object Id)
        [System.Windows.Forms.SendKeys]::SendWait('^{ESC}')
        Start-Sleep -Seconds 2
        [System.Windows.Forms.SendKeys]::SendWait('Audio Converter')
        Start-Sleep -Seconds 3
        [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
        $p = Wait-Until { Get-Process AudioConverter -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id } | Select-Object -First 1 } 30 'app launched from Start search'
        if ($p.Path -ine $ExePath) { throw "Start search launched $($p.Path), expected $ExePath" }
        return $p
    }
    if ($UseShortcut) {
        $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Audio Converter.lnk'
        $before = @(Get-Process AudioConverter -ErrorAction SilentlyContinue | ForEach-Object Id)
        Start-Process -FilePath $lnk
        return Wait-Until { Get-Process AudioConverter -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id } | Select-Object -First 1 } 30 'app process'
    }
    return Start-Process -FilePath $ExePath -PassThru
}

function Get-ExplorerItem([string]$file) {
    $folder = Split-Path $file -Parent
    $leaf = Split-Path $file -Leaf
    Start-Process explorer.exe -ArgumentList "/select,`"$file`""
    $explorer = Wait-Until {
        $UIA::RootElement.FindAll($Tree::Children, (New-Object $Cond($UIA::ClassNameProperty, 'CabinetWClass'))) |
            Where-Object { $_.Current.Name -like "*$(Split-Path $folder -Leaf)*" } | Select-Object -First 1
    } 20 'Explorer window'
    $item = Wait-Until { Find-ExplorerItem $explorer $leaf } 20 "Explorer item $leaf"
    return @{ Window = $explorer; Item = $item }
}

function Find-ExplorerItem($explorer, [string]$leaf) {
    # Explorer shows "name" instead of "name.ext" when file extensions are hidden.
    foreach ($candidate in @($leaf, [IO.Path]::GetFileNameWithoutExtension($leaf))) {
        $found = $explorer.FindFirst($Tree::Descendants, (New-Object System.Windows.Automation.AndCondition(
            (New-Object $Cond($UIA::NameProperty, $candidate)),
            (New-Object $Cond($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))))
        if ($found) { return $found }
    }
}

function Close-Explorer($explorer) {
    try { $explorer.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { }
}

function Move-Window($element, [double]$x, [double]$y, [double]$w, [double]$h) {
    $wp = $element.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    if ($wp.Current.WindowVisualState -ne 'Normal') { $wp.SetWindowVisualState('Normal'); Start-Sleep -Milliseconds 300 }
    $t = $element.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    $t.Resize($w, $h); $t.Move($x, $y)
}

function Drag-ToDropZone($explorerItem, $window) {
    # Place Explorer and the app side by side so the drop target is not covered.
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $half = [Math]::Floor($wa.Width / 2)
    Move-Window $explorerItem.Window $wa.Left $wa.Top ($half - 10) ([Math]::Min(700, $wa.Height))
    Move-Window $window ($wa.Left + $half) $wa.Top ([Math]::Min(680, $half)) ([Math]::Min(760, $wa.Height))
    [Input]::SetForegroundWindow([IntPtr]$explorerItem.Window.Current.NativeWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 800
    $explorerItem.Item.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
    Start-Sleep -Milliseconds 300
    $src = $explorerItem.Item.Current.BoundingRectangle
    $zone = (Find-ById $window 'DropZone').Current.BoundingRectangle
    [Input]::Drag([int]($src.X + [Math]::Min(40, $src.Width / 2)), [int]($src.Y + $src.Height / 2),
                  [int]($zone.X + $zone.Width / 2), [int]($zone.Y + $zone.Height / 2))
}

# ---------------------------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $WorkDir, $ScreenshotDir | Out-Null
$installDir = Split-Path $ExePath -Parent
$ffmpeg = Join-Path $installDir 'ffmpeg\ffmpeg.exe'
$ffprobe = Join-Path $installDir 'ffmpeg\ffprobe.exe'
$song = Join-Path $WorkDir 'GUI Test Song.wav'
$second = Join-Path $WorkDir 'Dragged Ünïcødé song.wav'
$long = Join-Path $WorkDir 'Long recording.flac'
$notAudio = Join-Path $WorkDir 'not audio.mp3'
& $ffmpeg -v error -y -f lavfi -i 'aevalsrc=0.4*sin(2*PI*440*t)|0.4*sin(2*PI*660*t):s=44100:d=5' -c:a pcm_s16le $song
Copy-Item $song $second
& $ffmpeg -v error -y -f lavfi -i 'sine=frequency=300:sample_rate=44100:duration=7200' -ac 2 -c:a flac -compression_level 0 $long
Set-Content -Path $notAudio -Value 'This is not audio.'

$proc = Start-App
$window = Get-AppWindow $proc.Id
Wait-Status $window 'Ready for a file' 30
$how = if ($UseStartMenuSearch) { 'Start menu search' } elseif ($UseShortcut) { 'Start menu shortcut' } else { $ExePath }
Write-Result 'Launch' $true "pid $($proc.Id) from $($proc.Path), via $how"
Save-Screenshot $window '01-idle' | Out-Null

# 1. File picker → FLAC
Choose-FileWithDialog $window $proc.Id $song
Wait-Status $window 'Ready to convert'
$name = Get-Text $window 'ProposedFileName'
Write-Result 'File picker selects file' ((Get-Text $window 'InputFileName') -eq 'GUI Test Song.wav') "proposed '$name'"
Write-Result 'Default format MP3 + naming' ($name -eq 'GUI Test Song (mp3).mp3') $name
Select-Format $window 'FLAC'
$name = Get-Text $window 'ProposedFileName'
Write-Result 'Format change updates preview' ($name -eq 'GUI Test Song (flac).flac') $name
Save-Screenshot $window '02-ready' | Out-Null
Invoke-Element (Find-ById $window 'ConvertButton')
Wait-Status $window 'Conversion complete' 60
$out = Join-Path $WorkDir 'GUI Test Song (flac).flac'
$codec = & $ffprobe -v error -show_entries stream=codec_name -of csv=p=0 $out
Write-Result 'Convert via GUI (FLAC)' ((Test-Path $out) -and $codec -eq 'flac') "codec=$codec"
Write-Result 'Success actions shown' ([bool](Find-ById $window 'OpenFileButton') -and [bool](Find-ById $window 'ShowInFolderButton'))
Save-Screenshot $window '03-success' | Out-Null
Write-Result 'Preview advances after success' ((Get-Text $window 'ProposedFileName') -eq 'GUI Test Song (2) (flac).flac') (Get-Text $window 'ProposedFileName')

# 2. Drag and drop from Explorer → MP3
$exp = Get-ExplorerItem $second
Drag-ToDropZone $exp $window
Close-Explorer $exp.Window
try {
    Wait-Status $window 'Ready to convert' 20
    $ok = (Get-Text $window 'InputFileName') -eq (Split-Path $second -Leaf)
    Write-Result 'Drag and drop selects file' $ok (Get-Text $window 'InputFileName')
    Select-Format $window 'MP3'
    Invoke-Element (Find-ById $window 'ConvertButton')
    Wait-Status $window 'Conversion complete' 60
    $out2 = Join-Path $WorkDir 'Dragged Ünïcødé song (mp3).mp3'
    Write-Result 'Convert dropped file (MP3)' (Test-Path -LiteralPath $out2) $out2
}
catch { Write-Result 'Drag and drop selects file' $false $_.Exception.Message }

# 3. Two files dragged at once
try {
    $exp = Get-ExplorerItem $song
    $other = Find-ExplorerItem $exp.Window (Split-Path $second -Leaf)
    $other.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).AddToSelection()
    Start-Sleep -Milliseconds 300
    Drag-ToDropZone $exp $window
    Close-Explorer $exp.Window
    Wait-Status $window 'One audio file at a time' 15
    Write-Result 'Multiple dropped files rejected' ((Get-Text $window 'StatusMessage') -like '*one audio file at a time*') (Get-Text $window 'StatusMessage')
}
catch { Write-Result 'Multiple dropped files rejected' $false $_.Exception.Message }

# 4. Not audio
Choose-FileWithDialog $window $proc.Id $notAudio
Wait-Status $window "Can't use this file" 20
Write-Result 'Non-audio file explained' ((Get-Text $window 'StatusMessage') -eq 'This file does not contain readable audio. Choose a supported audio file.') (Get-Text $window 'StatusMessage')
Save-Screenshot $window '04-error' | Out-Null

# 5. Long recording: progress + cancel
Choose-FileWithDialog $window $proc.Id $long
Wait-Status $window 'Ready to convert' 30
Select-Format $window 'MP3'
Invoke-Element (Find-ById $window 'ConvertButton')
$progress = Wait-Until { $t = Get-Text $window 'ProgressText'; if ($t -match '^\d+% ') { $t } } 30 'percentage progress'
Save-Screenshot $window '05-converting' | Out-Null
$progress2 = Wait-Until { $t = Get-Text $window 'ProgressText'; if ($t -match '^\d+% ' -and $t -ne $progress) { $t } } 30 'progress to advance'
Write-Result 'Real progress shown' $true "$progress → $progress2"
Invoke-Element (Find-ById $window 'CancelButton')
Wait-Status $window 'Conversion canceled' 30
Start-Sleep -Milliseconds 500
$leftovers = Get-ChildItem -LiteralPath $WorkDir -Force | Where-Object { $_.Name -like 'Long recording (*' -or $_.Name -like '.audioconverter-*' }
$children = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($proc.Id)" | Where-Object Name -in 'ffmpeg.exe', 'ffprobe.exe'
Write-Result 'Cancel removes partial output' (-not $leftovers) (($leftovers | ForEach-Object Name) -join ', ')
Write-Result 'Cancel stops FFmpeg' (-not $children)

# 6. Resize
$transform = $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
$transform.Resize(300, 300)
Start-Sleep -Milliseconds 500
$r = $window.Current.BoundingRectangle
Save-Screenshot $window '06-minimum-size' | Out-Null
$transform.Resize(1100, 900)
Start-Sleep -Milliseconds 500
$r2 = $window.Current.BoundingRectangle
Save-Screenshot $window '07-large' | Out-Null
Write-Result 'Resize honors minimum size' ($r.Width -ge 440 -and $r.Height -ge 460) ("min {0}x{1}, large {2}x{3}" -f $r.Width, $r.Height, $r2.Width, $r2.Height)
$transform.Resize(680, 760)

# 7. Close during conversion → confirm → clean exit
Invoke-Element (Find-ById $window 'ConvertButton')
Wait-Until { (Get-Text $window 'ProgressText') -match '^\d+% ' } 30 'conversion to start' | Out-Null
$window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
$box = Wait-Until { $window.FindFirst($Tree::Children, (New-Object $Cond($UIA::ClassNameProperty, '#32770'))) } 10 'close confirmation'
Write-Result 'Close asks for confirmation' ($box.Current.Name -eq 'Audio Converter')
$yes = $box.FindFirst($Tree::Descendants, (New-Object $Cond($UIA::NameProperty, 'Yes')))
try { Invoke-Element $yes } catch { [Input]::Click([IntPtr]$yes.Current.NativeWindowHandle) }
$exited = $proc.WaitForExit(30000)
$leftovers = Get-ChildItem -LiteralPath $WorkDir -Force | Where-Object { $_.Name -like 'Long recording (*' -or $_.Name -like '.audioconverter-*' }
$ff = Get-Process ffmpeg -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$installDir*" }
Write-Result 'Close during conversion cleans up' ($exited -and -not $leftovers -and -not $ff) "exited=$exited leftovers=$(($leftovers | ForEach-Object Name) -join ', ')"

if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
Write-Host "Screenshots: $ScreenshotDir"
$failed = @($results | Where-Object Result -eq 'FAIL').Count
if ($failed -eq 0) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
exit $failed
