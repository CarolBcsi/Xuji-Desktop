# scripts/review-lifecycle470.ps1

- Require · function · L13-L13 — function Require([bool]$ok,[string]$message){if(!$ok){throw $message}}
- ValidateStages · function · L14-L29 — function ValidateStages($set,[string]$run)
- CompareSets · function · L30-L35 — function CompareSets($x,$y)
- Reject · function · L54-L58 — function Reject([string]$reason,[scriptblock]$act)
- Plain · function · L70-L74 — function Plain([string]$path,[bool]$folder)
- Tree · function · L90-L110 — function Tree([string]$phase)
