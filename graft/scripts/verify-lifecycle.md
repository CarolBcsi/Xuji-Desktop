# scripts/verify-lifecycle.ps1

- Require · function · L15-L15 — function Require($condition,[string]$message){if(!$condition){throw $message}}
- LocalOnly · function · L26-L34 — function LocalOnly([string]$path)
- Rows · function · L35-L41 — function Rows($database,[string]$table)
- InspectPackage · function · L42-L126 — function InspectPackage([string]$version,[string]$pin)
- CheckAccount · function · L149-L158 — function CheckAccount
- CheckRegistered · function · L159-L175 — function CheckRegistered($expected)
- ReadTree · function · L176-L189 — function ReadTree([string]$base)
- CompareTree · function · L190-L195 — function CompareTree([string]$base,$reference)
- SaveData · function · L196-L212 — function SaveData([string]$phase)
- ConfirmExact · function · L213-L216 — function ConfirmExact([string]$phrase)
- RunStage · function · L217-L266 — function RunStage([ValidateSet('INSTALL','UPGRADE','UNINSTALL','REINSTALL','REMOVEAGAIN')][string]$stage)
