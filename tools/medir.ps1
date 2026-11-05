# Mide desde afuera los recursos de TaskBar Monitor durante un tiempo (por defecto 1 hora), cada 5 segundos.
# Uso: .\tools\medir.ps1 -Minutos 60 -Salida dist\medicion.csv
param([int]$Minutos = 60, [string]$Salida = "dist\medicion.csv", [int]$Intervalo = 5)
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Gui { [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr h, uint flags); }
'@
$cores = [Environment]::ProcessorCount
"hora;cpu_pct;cpu_s_total;ws_mb;privada_mb;handles;hilos;gdi;user;git_vivos;cpu_sistema_pct" | Set-Content $Salida -Encoding UTF8
$prev = $null; $prevT = $null
$fin = (Get-Date).AddMinutes($Minutos)
while ((Get-Date) -lt $fin) {
    $p = Get-Process TaskbarMonitor -ErrorAction SilentlyContinue | Select-Object -First 1
    $now = Get-Date
    if ($p) {
        $cpuS = $p.TotalProcessorTime.TotalSeconds
        $pct = if ($prev -ne $null) { [math]::Round(100 * ($cpuS - $prev) / (($now - $prevT).TotalSeconds * $cores), 3) } else { 0 }
        $prev = $cpuS; $prevT = $now
        $gdi = [Gui]::GetGuiResources($p.Handle, 0); $user = [Gui]::GetGuiResources($p.Handle, 1)
        $git = @(Get-Process git -ErrorAction SilentlyContinue).Count
        $sys = (Get-Counter '\Processor Information(_Total)\% Processor Utility' -ErrorAction SilentlyContinue).CounterSamples[0].CookedValue
        ($now.ToString("HH:mm:ss"), $pct, [math]::Round($cpuS, 2), [math]::Round($p.WorkingSet64 / 1MB, 1), [math]::Round($p.PrivateMemorySize64 / 1MB, 1),
            $p.HandleCount, $p.Threads.Count, $gdi, $user, $git, [math]::Round($sys, 1)) -join ";" | Add-Content $Salida -Encoding UTF8
        $p.Dispose()
    }
    Start-Sleep -Seconds $Intervalo
}
