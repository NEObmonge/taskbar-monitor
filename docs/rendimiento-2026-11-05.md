# Medición de recursos — 2026-11-05, 09:11 → 10:11 (1 h, uso normal)

> Histórico: mide la versión de ese día. La app cambió mucho desde entonces (ya no tiene sesiones de Claude ni historial de CPU).

Versión 1.1.0.0. Hay dos fuentes:
- **Externa:** `tools/medir.ps1`, una muestra cada 5 s, 599 filas, guardada en `dist/medicion.csv`.
- **Interna:** `Profiler.cs` con `Profile=1` en config.ini. Escribe un renglón por tramo y por minuto en `%LOCALAPPDATA%\TaskbarMonitor\perfil.csv`.

## Consumo total

| Métrica | Promedio | p95 | Máx | Inicio → fin |
|---|---|---|---|---|
| CPU (% del equipo, 8 núcleos lógicos) | 1,08 % | 1,43 % | 2,67 % | 0,83 → 1,24 |
| CPU acumulada | — | — | — | 155,5 s en 3600 s ≈ **4,3 % de un núcleo** |
| Memoria privada | 60,7 MB | 62,5 | 62,7 | 58,2 → 62,2 |
| Working set | 133 MB | 136 | 137 | 122 → 134 |
| Handles | 875 | 894 | 912 | 853 → 872 (estable) |
| Hilos | 18 | 22 | 28 | 26 → 19 |
| GDI / USER | 37 / 32 | 37 / 33 | 41 / 34 | estables, sin fugas |
| git.exe vivos a la vez | 0,1 | 0 | 8 | ráfagas al hacer `git status` |

Memoria privada por bloque de 10 min: 58,1 → 59,5 → 60,8 → 61,4 → 61,8 → 62,0 → 62,2 MB.
- Crece unos 4 MB/h, pero se va aplanando. Parece el heap del GC asentándose y no una fuga.
- Para confirmarlo, repetir la medición durante 8 h o más.

La CPU sube un poco al final (1,08 % → 1,25 %). Coincide con más actividad de Claude y de compilaciones.

## Dónde se va el tiempo (perfil interno, total de la hora)

| Tramo | Veces | ms total | ms prom | ms máx | Hilo |
|---|---|---|---|---|---|
| ui: Frame (anim 16 ms) — incluye dibujar barra | 142 786 | 179 232 | 1,26 | 392 | UI |
| ↳ ui: dibujar barra (`Render`) | 146 568 | 158 615 | 1,08 | 392 | UI |
| claude: sesiones (`ClaudeSession.LoadAll`) | 1 701 | 113 227 | 66,6 | 607 | worker |
| repos: git status de cada repo (`LoadRepos`) | 59 | 44 295 | 751 | 1 358 | worker |
| procesos: muestreo (`SampleProcesses`) | 1 699 | 25 955 | 15,3 | 1 372 | worker |
| ui: Tick cada 1 s | 3 600 | 9 708 | 2,7 | 849 | UI |
| ui: dibujar tarjeta (`popup.Frame`) | 4 102 | 8 164 | 2,0 | 16 | UI |
| compilaciones: MSBuild | 1 699 | 4 793 | 2,8 | 286 | worker |
| jira: consulta | 12 | 4 337 | 361 | 950 | worker (red) |
| calendario: consulta | 6 | 3 519 | 586 | 1 074 | worker (red) |
| cpu: contador de utilidad | 3 397 | 2 603 | 0,8 | 249 | — |
| ui: TrackMouse (40 ms) | 76 725 | 1 357 | 0,02 | 65 | UI |
| negrita: jira / wt (UI Automation) | 8 / 5 | 568 / 106 | 71 / 21 | 82 / 24 | — |
| historial: muestra | 3 601 | 219 | 0,06 | 17 | — |
| **procesos lanzados** | **429** | | | | |

Los tramos que leen archivos o la red miden tiempo de reloj, no CPU. Aun así, son los que más hacen trabajar al disco y a git.

## Hallazgos priorizados

### 1. La animación nunca se detiene. Es casi todo el costo de CPU.
- **Dato:** `Frame` corrió 142 786 veces en 3600 s, unas **40 veces por segundo durante toda la hora**. Con 1,26 ms por cuadro suma unos 179 s, del mismo orden que los 155 s de CPU de todo el proceso.
- **Causa:** `animTimer.Enabled` en `TaskbarMonitor.cs:3583` sigue en true si se cumple cualquiera de estas condiciones: `hotSeconds >= 30`, `buildsRunning.Length > 0` o `sessions.Any(s => s.NeedsYou)`. Esas condiciones mantienen un pulso o parpadeo que casi siempre está activo, porque casi siempre hay alguna sesión de Claude esperando.
- **Qué hacer:**
  - Separar la "animación de transición" (necesita fps altos y termina sola) del "pulso" (bastan 8–10 fps). Por ejemplo, un `pulseTimer` de 100 ms que solo llame a `Render`, o cambiar `animTimer.Interval` según qué esté pendiente.
  - En `Render`, guardar la firma del estado dibujado (valores redondeados, presencia, highlight, fase del pulso cuantizada) y no llamar a `UpdateLayeredWindow` si no cambió.
  - Ganancia esperada: −70 a −90 % de la CPU total.
- **Picos de 392 ms en `Render`:** coinciden con los primeros cuadros y con cambios de DPI o de posición. Revisar si `Reposition()` recrea bitmaps cada vez y cachear el `Bitmap`/`Graphics` de la barra por tamaño.

### 2. `ClaudeSession.LoadAll` cada 2 s: 113 s de disco por hora
- **Dato:** 66 ms en promedio, con picos de 607 ms. Corre 1 701 veces por hora y relee y parsea con JSON todos los `local_*.json` de `claude-code-sessions\**`, además de `claude_desktop_config.json` para el paneStore.
- **Qué hacer:**
  - Guardar un caché por archivo con la clave (ruta, LastWriteTimeUtc, Length) y solo volver a parsear los archivos que cambiaron.
  - Leer `claude_desktop_config.json` solo cuando cambie su mtime.
  - Opcional: usar un `FileSystemWatcher` sobre la carpeta y bajar el polling a 10 s como red de seguridad.
  - Ganancia esperada: el tramo bajaría a menos de 5 ms y casi sin E/S.

### 3. `git status` por repo cada 60 s: 429 procesos por hora
- **Dato:** 750 ms por pasada, con picos de 1,36 s. Lanza unos 7 procesos git en cada pasada (worktree list más status de cada worktree) y llega a 8 `git.exe` vivos a la vez.
- **Qué hacer:**
  - Antes de lanzar git, mirar el mtime de `.git/index`, `.git/HEAD` y `.git/worktrees/*/index`/`HEAD`. Si nada cambió, reutilizar el resultado anterior.
  - Otra opción es un `FileSystemWatcher` sobre esos archivos.
  - Usar `git status --porcelain=v2 --untracked-files=no` si no hacen falta los no rastreados; es mucho más rápido en repos grandes como NEOBusiness.
  - Ganancia esperada: de 429 a unos pocos procesos por hora.

### 4. `SampleProcesses` cada 2 s: 15 ms en promedio, picos de 1,4 s
- Revisar si usa `Process.GetProcesses()` y lee propiedades caras (MainModule, StartTime) que lanzan excepciones o abren handles.
- **Qué hacer:**
  - Pedir la memoria con `K32GetProcessMemoryInfo` solo para los top N.
  - Sacar el muestreo cuando ninguna tarjeta de CPU o RAM está abierta y el reporte de 24 h no lo necesita. El historial guarda por minuto, así que basta muestrear cada 10 s.
  - El pico de 1,4 s probablemente fue un proceso colgado o protegido; conviene ponerle un timeout o saltarlo.

### 5. Picos en `Tick` (849 ms máx, en el hilo de UI)
- Algo dentro de `Tick` ocasionalmente bloquea la UI casi 1 s.
- **Qué hacer:** instrumentar sus sub-pasos para encontrarlo. Sospechosos: UI Automation (negrita), lectura de archivos de estado o `Config` en el hilo de UI. Lo que haga E/S debería pasar al worker.

### 6. Menores (no tocar salvo que sobre tiempo)
- **TrackMouse cada 40 ms:** 0,02 ms por llamada, despreciable. Se podría apagar cuando el mouse está lejos de la barra.
- **Contador de utilidad:** 0,8 ms con un pico de 249 ms. Bien.
- **Jira y calendario:** 12 y 6 consultas por hora; el costo es solo de red. Bien.
- **UI Automation para negrita:** solo corre al abrir tarjetas, unos 70 ms. Bien.
- **Memoria:** el working set de 133 MB incluye WPF/UIAutomation cargados. Para reducir la privada se podrían cargar UIAutomation solo bajo demanda; ya es así si no se abren tarjetas.

## Cómo repetir la medición
1. Agregar `Profile=1` a `%LOCALAPPDATA%\TaskbarMonitor\config.ini` y reiniciar la app.
2. Ejecutar `powershell -File tools\medir.ps1 -Minutos 60 -Salida dist\medicion.csv`.
3. Analizar `dist\medicion.csv` junto con `%LOCALAPPDATA%\TaskbarMonitor\perfil.csv`, agrupando el segundo por `tramo`.
4. Quitar `Profile=1` al terminar.

**Objetivo después de las optimizaciones 1–3:** CPU promedio por debajo de 0,2 %, menos de 20 procesos git por hora y `claude: sesiones` por debajo de 5 ms.

## Resultado tras aplicar las optimizaciones 1–3

Mediciones de control: 10 min y 5 min, con el mismo uso.

| | Antes (1 h) | Después |
|---|---|---|
| CPU promedio | 1,08 % | **0,23 %** (−79 %) |
| Cuadros redibujados por segundo | ~40 | ~9 |
| `claude: sesiones`, ms por vuelta | 66,6 | **5,0** |
| Procesos git por hora | 429 | **~78** (13 en 10 min) |
| Memoria privada | 61 MB | 57–64 MB (igual) |

Cambios aplicados:
- **Animación.**
  - Los anillos se detienen cuando les falta menos de 0,25 % para llegar (`Anim.Approach` con `snap`). Antes nunca terminaban antes de la siguiente muestra.
  - Los anillos se animan a 30 fps, las transiciones a 60 y los pulsos a 10.
- **Sesiones de Claude.**
  - Se guarda en caché el JSON de cada archivo de la app según su fecha de modificación.
  - Si una sesión no tiene archivo, no se vuelve a buscar durante 60 s. Esa búsqueda recorría todos los `local_*.json` en cada vuelta.
- **git.**
  - Se reutiliza el `git status` mientras no cambien el `index` ni el `HEAD` de cada worktree, con un máximo de 5 min de antigüedad.
  - `worktree list` solo se vuelve a correr cuando cambia `.git\worktrees`.
  - El botón de refrescar y el borrado de un worktree fuerzan una lectura nueva.

Siguientes pasos posibles: `SampleProcesses` (hallazgo 4) es ahora el tramo de fondo más caro, y quedan los picos de `Tick` (hallazgo 5).
