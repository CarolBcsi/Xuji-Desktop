# scripts/verify-progress.ps1

- Require · function · L8-L8 — function Require($ok,[string]$why){if(!$ok){throw "BLOCK: $why"}}
- Index · function · L9-L23 — function Index($rows,$reference)
- IsDone · function · L24-L28 — function IsDone($row)
- Threshold · function · L29-L32 — function Threshold([int]$start,[int]$end)
- Progress · function · L33-L36 — function Progress($start,$end)
- Proof · function · L37-L49 — function Proof($key,$item,$fresh,$record,$seen)
- Reject · function · L50-L53 — function Reject($label,[scriptblock]$case)
