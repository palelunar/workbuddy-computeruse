param([string]$Title)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$form = New-Object System.Windows.Forms.Form
$form.Text = $Title
$form.ClientSize = New-Object System.Drawing.Size(540, 180)
$form.StartPosition = 'CenterScreen'
$form.Font = New-Object System.Drawing.Font('Segoe UI', 14)
$form.TopMost = $true

$inputBox = New-Object System.Windows.Forms.TextBox
$inputBox.SetBounds(24, 24, 490, 38)
$inputBox.AccessibleName = 'Fixture input'
$form.Controls.Add($inputBox)

$button = New-Object System.Windows.Forms.Button
$button.Text = 'Apply test'
$button.SetBounds(24, 72, 160, 45)
$form.Controls.Add($button)

$result = New-Object System.Windows.Forms.Label
$result.Text = 'Waiting for input'
$result.SetBounds(24, 129, 490, 38)
$form.Controls.Add($result)
$button.Add_Click({ $result.Text = 'Applied: ' + $inputBox.Text })

$form.Add_Shown({ [Console]::WriteLine('ready'); $inputBox.Focus() | Out-Null })
[System.Windows.Forms.Application]::Run($form)
$form.Dispose()
