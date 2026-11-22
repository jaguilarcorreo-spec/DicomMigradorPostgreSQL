<#
.SYNOPSIS
    Encuentra estudios con StudyInstanceUID correlativos que el C-FIND por fecha/hora no
    devuelve enteros porque el PACS corta las respuestas (GE: 500).

.DESCRIPTION
    Caso: una RM del 23/03/2026 a las 13:15:20 en la que el equipo dio un StudyInstanceUID
    distinto a cada imagen. Todos los «estudios» comparten fecha, hora, modalidad, paciente,
    AccessionNumber y StudyID, así que ninguna búsqueda los separa y el PACS corta en 500.
    Sus UID son correlativos:  <Prefijo><N><Sufijo>  (p. ej. 1.2.840.113619.2.94.485152715053.1.5733574.1).

    El script genera todos los UID del intervalo [Desde - Margen, Hasta + Margen] y pregunta al
    PACS por ellos en tandas de -Tanda UID por C-FIND (búsqueda por LISTA de UID, que no tiene
    comodines pero sí admite varios valores). Cada consulta devuelve solo los que existen, muy
    por debajo del tope del PACS. Deja los encontrados en un CSV que se puede importar en MOVE
    (columnas StudyInstanceUID, StudyDate, StudyTime, Modality: sin datos del paciente).

    Solo consulta (C-FIND): no mueve ni modifica nada en el PACS.

.EXAMPLE
    .\Buscar-UidsCorrelativos.ps1 -FindScu C:\dcmtk\bin\findscu.exe -CallingAet MIG_VNA_PRE `
        -CalledAet AE_ARCH2 -PacsHost 10.138.7.69 -Port 104
#>
param(
    [Parameter(Mandatory)] [string] $FindScu,          # ruta de findscu.exe (DCMTK)
    [Parameter(Mandatory)] [string] $CallingAet,       # AE local que MOVE usa con ese PACS
    [Parameter(Mandatory)] [string] $CalledAet,        # AE del PACS
    [Parameter(Mandatory)] [string] $PacsHost,         # IP o nombre del PACS
    [Parameter(Mandatory)] [int]    $Port,             # puerto DICOM del PACS
    [string] $Prefijo = '1.2.840.113619.2.94.485152715053.1.',
    [string] $Sufijo  = '.1',
    [long]   $Desde   = 5733574,
    [long]   $Hasta   = 5734945,
    [int]    $Margen  = 300,                           # números extra a cada lado del intervalo
    [int]    $Tanda   = 50,                            # UID por consulta
    [int]    $Timeout = 60,                            # segundos máx. de conexión y de espera de respuesta
    [string] $Salida  = '.\uids_encontrados.csv'
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $FindScu)) { throw "No encuentro findscu en '$FindScu'." }

$ini = $Desde - $Margen
$fin = $Hasta + $Margen
$numeros = $ini..$fin
$totalConsultas = [Math]::Ceiling($numeros.Count / $Tanda)
Write-Host "Intervalo $ini → $fin ($($numeros.Count) candidatos), tandas de $Tanda UID: $totalConsultas consultas." -ForegroundColor Cyan
Write-Host "PACS $CalledAet @ $PacsHost`:$Port · AE local $CallingAet · tiempo máximo por consulta $Timeout s" -ForegroundColor Cyan
$reloj = [Diagnostics.Stopwatch]::StartNew()

# Lee las respuestas de findscu (-v): un bloque por «Find Response» con los atributos pedidos.
function Read-Responses([string[]] $lineas) {
    $res = @(); $cur = $null
    foreach ($l in $lineas) {
        if ($l -match 'Find Response: \d+ \(Pending\)') { if ($cur) { $res += $cur }; $cur = @{} ; continue }
        if ($null -eq $cur) { continue }
        if ($l -match '\((\w{4}),(\w{4})\) \w\w \[([^\]]*)\]') {
            $tag = ($Matches[1] + $Matches[2]).ToLower()
            $val = $Matches[3].Trim()
            switch ($tag) {
                '0020000d' { $cur.Uid  = $val }
                '00080020' { $cur.Date = $val }
                '00080030' { $cur.Time = $val }
                '00080061' { $cur.Mod  = $val }
                '00201208' { $cur.Inst = $val }
            }
        }
    }
    if ($cur) { $res += $cur }
    return $res | Where-Object { $_.Uid }
}

$encontrados = @{}
$consultas = 0
for ($i = 0; $i -lt $numeros.Count; $i += $Tanda) {
    $lote  = $numeros[$i..([Math]::Min($i + $Tanda, $numeros.Count) - 1)]
    $lista = ($lote | ForEach-Object { "$Prefijo$_$Sufijo" }) -join '\'
    # -to/-ta/-td: tiempo máximo de conexión, de asociación y de espera de cada respuesta. Sin
    # ellos findscu espera indefinidamente si el PACS no contesta.
    $fsArgs = @('-v', '-S', '-to', "$Timeout", '-ta', "$Timeout", '-td', "$Timeout",
               '-aet', $CallingAet, '-aec', $CalledAet, $PacsHost, "$Port",
               '-k', 'QueryRetrieveLevel=STUDY',
               '-k', "StudyInstanceUID=$lista",
               '-k', 'StudyDate', '-k', 'StudyTime', '-k', 'ModalitiesInStudy', '-k', 'NumberOfStudyRelatedInstances')
    # Antes de lanzarla: si el PACS no contesta, se ve en qué consulta y desde qué hora espera.
    Write-Host ("[{0:HH:mm:ss}] Consulta {1,3}/{2}: N {3}–{4}… " -f (Get-Date), ($consultas + 1), $totalConsultas, $lote[0], $lote[-1]) -NoNewline
    $t0 = $reloj.Elapsed
    # findscu escribe en stderr: se une y se pasa a texto (en PowerShell 5.1 llegan como
    # ErrorRecord y, con ErrorActionPreference = Stop, la primera línea cortaría el script).
    $ErrorActionPreference = 'Continue'
    $salidaFind = & $FindScu @fsArgs 2>&1 | ForEach-Object { "$_" }
    $codigo = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $consultas++
    if ($codigo -ne 0) {
        Write-Warning "Consulta $consultas (N $($lote[0])–$($lote[-1])) terminó con código $codigo."
        $salidaFind | Select-Object -Last 5 | ForEach-Object { Write-Host "   $_" -ForegroundColor DarkGray }
    }
    $resp = Read-Responses $salidaFind
    foreach ($r in $resp) { $encontrados[$r.Uid] = $r }
    $dur = ($reloj.Elapsed - $t0).TotalSeconds
    $resta = ($reloj.Elapsed.TotalSeconds / $consultas) * ($totalConsultas - $consultas)
    Write-Host ("{0,2} encontrados (total {1}) · {2:N1} s · quedan ~{3:N0} s" -f @($resp).Count, $encontrados.Count, $dur, $resta) -ForegroundColor Gray

    # Comprobación: la tanda que incluye -Desde (un UID que sabemos que existe) tiene que
    # devolver algo. Si no, el PACS probablemente no admite la búsqueda por lista de UID (o el
    # AE no tiene permiso): no tiene sentido seguir.
    if ($lote -contains $Desde -and @($resp).Count -eq 0) {
        throw "La tanda que incluye el UID conocido $Prefijo$Desde$Sufijo no devolvió nada: parece que el PACS no admite listas de StudyInstanceUID en el C-FIND (o rechazó la consulta; mira la salida de arriba)."
    }
}

if ($encontrados.Count -eq 0) {
    Write-Warning "No se encontró ningún estudio."
    return
}

$nums = $encontrados.Keys | ForEach-Object { [long]($_.Substring($Prefijo.Length, $_.Length - $Prefijo.Length - $Sufijo.Length)) } | Sort-Object
$encontrados.Values |
    Sort-Object { [long]($_.Uid.Substring($Prefijo.Length, $_.Uid.Length - $Prefijo.Length - $Sufijo.Length)) } |
    ForEach-Object { [pscustomobject]@{ StudyInstanceUID = $_.Uid; StudyDate = $_.Date; StudyTime = $_.Time; Modality = $_.Mod } } |
    Export-Csv -Path $Salida -NoTypeInformation -Encoding UTF8

$imgs = ($encontrados.Values | Where-Object { $_.Inst -match '^\d+$' } | ForEach-Object { [int]$_.Inst } | Measure-Object -Sum).Sum
Write-Host ""
Write-Host ("Estudios encontrados: {0} en {1} consultas ({2:N0} s) · imágenes según el PACS: {3}" -f $encontrados.Count, $consultas, $reloj.Elapsed.TotalSeconds, $imgs) -ForegroundColor Green
Write-Host "N mínimo encontrado: $($nums[0]) · N máximo: $($nums[-1])"
if ($nums[0] -le $ini -or $nums[-1] -ge $fin) {
    Write-Warning "Hay estudios en el borde del intervalo buscado: el examen puede seguir más allá. Repite con un -Margen mayor."
}
Write-Host "CSV: $((Resolve-Path $Salida).Path)"
