# scripts/Watch-Direct1219.ps1

- Write-ReceiptStatus · function · L5-L5 — function Write-ReceiptStatus([string]$message){Add-Content -LiteralPath "$dir/status.txt" -Value "$(Get-Date -Format s) $message" -Encoding utf8}
- Test-ProxyEnabled · function · L6-L6 — function Test-ProxyEnabled { $v=Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'; return ($v.ProxyEnable -eq 1 -or [bool]$v.AutoConfigURL) }
