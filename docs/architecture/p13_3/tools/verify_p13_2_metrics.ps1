param(
    [string]$DocsDir = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) "p13")
)

$ErrorActionPreference = "Stop"

$metricsCsv = Join-Path $DocsDir "P13_CAMPAIGN_METRICS_V2.csv"
$cmCsv      = Join-Path $DocsDir "P13_CONFUSION_MATRIX_V2.csv"

if (-not (Test-Path $metricsCsv)) { throw "Missing $metricsCsv" }
if (-not (Test-Path $cmCsv))      { throw "Missing $cmCsv" }

function Calc-Metric([double]$num, [double]$den) {
    if ($den -le 0) { return $null }
    return ($num / $den)
}

function Fmt-Metric($v) {
    if ($null -eq $v) { return "N/A" }
    return $v.ToString("F4", [System.Globalization.CultureInfo]::InvariantCulture)
}

Write-Output "=== P13.2 INDEPENDENT RAW-LOG RECOMPUTATION ==="

$cmRows = Import-Csv $cmCsv
$mismatches = 0
$sensorPrecs = @(); $sensorRecs = @(); $sensorF1s = @()
$classPrecs  = @(); $classRecs  = @(); $classF1s  = @()

foreach ($r in $cmRows) {
    $tp = [double]$r.tp; $tn = [double]$r.tn; $fp = [double]$r.fp; $fn = [double]$r.fn
    $prec = Calc-Metric $tp ($tp + $fp)
    $rec  = Calc-Metric $tp ($tp + $fn)
    $spec = Calc-Metric $tn ($tn + $fp)
    $fpr  = Calc-Metric $fp ($fp + $tn)
    $fdr  = Calc-Metric $fp ($tp + $fp)
    $f1   = if ($null -ne $prec -and $null -ne $rec -and ($prec + $rec) -gt 0) {
        [Math]::Round((2.0 * $prec * $rec) / ($prec + $rec), 4)
    } else { $null }

    $checks = @(
        @("precision",   $prec, $r.precision),
        @("recall",      $rec,  $r.recall),
        @("specificity", $spec, $r.specificity),
        @("f1",          $f1,   $r.f1),
        @("fpr",         $fpr,  $r.fpr),
        @("fdr",         $fdr,  $r.fdr)
    )

    foreach ($c in $checks) {
        $calcVal = $c[1]
        $csvStr  = $c[2]
        if ($null -eq $calcVal) {
            if ($csvStr -ne "N/A") {
                Write-Output "MISMATCH [$($r.layer)/$($r.scope)] $($c[0]): recomputed=N/A csv=$csvStr"
                $mismatches++
            }
        }
        else {
            if ($csvStr -eq "N/A") {
                Write-Output "MISMATCH [$($r.layer)/$($r.scope)] $($c[0]): recomputed=$(Fmt-Metric $calcVal) csv=N/A"
                $mismatches++
            }
            else {
                $csvVal = [double]::Parse($csvStr, [System.Globalization.CultureInfo]::InvariantCulture)
                if ([Math]::Abs($calcVal - $csvVal) -gt 0.00011) {
                    Write-Output "MISMATCH [$($r.layer)/$($r.scope)] $($c[0]): recomputed=$(Fmt-Metric $calcVal) csv=$csvStr"
                    $mismatches++
                }
            }
        }
    }

    if ($r.layer -eq "sensor") {
        if ($null -ne $prec) { $sensorPrecs += $prec }
        if ($null -ne $rec)  { $sensorRecs  += $rec  }
        if ($null -ne $f1)   { $sensorF1s   += $f1   }
    }
    elseif ($r.layer -eq "class") {
        if ($null -ne $prec) { $classPrecs += $prec }
        if ($null -ne $rec)  { $classRecs  += $rec  }
        if ($null -ne $f1)   { $classF1s   += $f1   }
    }
}

$runRows = Import-Csv $metricsCsv
$sumTp = ($runRows | Measure-Object -Property obj_tp -Sum).Sum
$sumTn = ($runRows | Measure-Object -Property obj_tn -Sum).Sum
$sumFp = ($runRows | Measure-Object -Property obj_fp -Sum).Sum
$sumFn = ($runRows | Measure-Object -Property obj_fn -Sum).Sum

$microPrec = Calc-Metric $sumTp ($sumTp + $sumFp)
$microRec  = Calc-Metric $sumTp ($sumTp + $sumFn)
$microSpec = Calc-Metric $sumTn ($sumTn + $sumFp)
$microF1   = [Math]::Round((2.0 * $microPrec * $microRec) / ($microPrec + $microRec), 4)

$macroSensorPrec = [Math]::Round(($sensorPrecs | Measure-Object -Average).Average, 4)
$macroSensorRec  = [Math]::Round(($sensorRecs  | Measure-Object -Average).Average, 4)
$macroSensorF1   = [Math]::Round(($sensorF1s   | Measure-Object -Average).Average, 4)

$macroClassPrec  = [Math]::Round(($classPrecs  | Measure-Object -Average).Average, 4)
$macroClassRec   = [Math]::Round(($classRecs   | Measure-Object -Average).Average, 4)
$macroClassF1    = [Math]::Round(($classF1s    | Measure-Object -Average).Average, 4)

Write-Output "Rows Checked (Confusion CSV): $($cmRows.Count), Formula Mismatches: $mismatches"
Write-Output "Run CSV Row Count: $($runRows.Count)"
Write-Output "Micro Totals: TP=$sumTp TN=$sumTn FP=$sumFp FN=$sumFn | Precision=$(Fmt-Metric $microPrec) Recall=$(Fmt-Metric $microRec) Specificity=$(Fmt-Metric $microSpec) F1=$(Fmt-Metric $microF1)"
Write-Output "Macro (Per-Sensor, valid-denom): Precision=$macroSensorPrec Recall=$macroSensorRec F1=$macroSensorF1"
Write-Output "Macro (Per-Class,  valid-denom): Precision=$macroClassPrec Recall=$macroClassRec F1=$macroClassF1"

# Verify zero-positive edge cases directly on run CSV (TP=0, FP>0, FN=0 -> precision=0.0000, recall=N/A, fdr=1.0000)
$edgeRows = $runRows | Where-Object { ([int]$_.obj_tp -eq 0) -and ([int]$_.obj_fp -gt 0) -and ([int]$_.obj_fn -eq 0) }
$edgeBad = $edgeRows | Where-Object { $_.obj_precision -ne "0.0000" -or $_.obj_recall -ne "N/A" -or $_.obj_fdr -ne "1.0000" }
Write-Output "Edge Case (TP=0,FP>0,FN=0) Rows: $($edgeRows.Count), Violations: $($edgeBad.Count)"

if ($mismatches -gt 0 -or $edgeBad.Count -gt 0) {
    exit 1
}
Write-Output "AUDIT_VERIFICATION=PASS"
