# TaskBar Monitor

Widget para la barra de tareas de Windows 11 (y 10) que se ve como los íconos nativos: anillos de CPU y RAM, y
indicadores que aparecen solo cuando hay algo que mostrar.

| Indicador | Qué muestra | Clic |
|---|---|---|
| CPU y RAM | Anillo con el porcentaje, medido como el Administrador de tareas. Al pasar el mouse: gráfico de 60 s, procesos que más consumen (con botón para detenerlos) y un botón que genera un reporte en texto de las últimas 24 horas. | Administrador de tareas |
| Compilaciones | Mientras corre MSBuild: repositorio, rama y tiempo; al terminar, si salió bien. | Carpeta del repositorio |
| Claude | Sesiones de Claude Code y su estado (te pregunta, pide permiso, terminó, trabajando, error). Una sesión que terminó y ya abriste en la app de Claude deja de avisar, igual que el punto de la app. | La sesión más urgente en la app de Claude |
| Jira | Tus tickets abiertos. Desde la tarjeta se elige cómo agruparlos y ordenarlos; clic en un ticket lo abre. | La dirección configurada (o tus tickets) |
| Worktrees | Repos y worktrees con cambios sin commit. | Abre GitHub Desktop; en el panel, cada worktree se abre en GitHub Desktop (o su carpeta, según Ajustes) y su menú ⋯ tiene más opciones |
| Calendario | Siempre al final. Muestra el nombre y los minutos de la reunión en curso o de la próxima hora. | Unirse a la reunión |

Doble clic o clic derecho en el widget abre **Ajustes**, donde cada persona configura lo suyo. Todo se aplica al momento.
Para moverlo, arrastrarlo a lo largo de la barra de tareas: la posición se recuerda. Los íconos llevan un espaciado
con 10 px a cada lado (5 px en los anillos).

## Instalar

1. Descargar `TaskbarMonitor.exe` de la [última versión](https://github.com/NEObmonge/taskbar-monitor/releases/latest).
2. Abrirlo. Si Windows muestra "Windows protegió su PC", tocar **Más información → Ejecutar de todas formas**
   (la app no está firmada).
3. La app se instala sola para tu usuario, sin permisos de administrador, y abre **Ajustes** para configurar lo tuyo.

Para desinstalarla: **Configuración → Aplicaciones instaladas → TaskBar Monitor → Desinstalar**.

Las versiones nuevas llegan solas: la app revisa los releases de GitHub al abrir y cada 6 horas, y si hay una nueva muestra un ícono de descarga en el taskbar para actualizar con un clic. En **Ajustes → General** se puede buscar a mano y también exportar o importar las preferencias (sin tokens ni sesiones) para pasárselas a otra persona.

## Capturas

Las capturas son simuladas, con datos de ejemplo. Se generan con `tools\screenshots.cs` (compilarlo con `csc` y
ejecutarlo con la carpeta de salida, por ejemplo `docs\screenshots`).

**Barra de tareas** (claro y oscuro): CPU, RAM, Claude, Jira, worktrees y la próxima reunión.

![Barra de tareas, tema claro](docs/screenshots/taskbar-claro.png)
![Barra de tareas, tema oscuro](docs/screenshots/taskbar-oscuro.png)

| | Claro | Oscuro |
|---|---|---|
| CPU y RAM | ![](docs/screenshots/panel-cpu.png) | ![](docs/screenshots/panel-cpu-oscuro.png) |
| Claude | ![](docs/screenshots/panel-claude.png) | ![](docs/screenshots/panel-claude-oscuro.png) |
| Jira | ![](docs/screenshots/panel-jira.png) | ![](docs/screenshots/panel-jira-oscuro.png) |
| Calendario | ![](docs/screenshots/panel-calendario.png) | ![](docs/screenshots/panel-calendario-oscuro.png) |
| Worktrees | ![](docs/screenshots/panel-repositorios.png) | ![](docs/screenshots/panel-repositorios-oscuro.png) |

## Requisitos

- Windows 10 u 11.
- .NET Framework 4.8 (viene con Windows).
- Opcional: `git` en el PATH para el indicador de worktrees.

## Compilar e instalar

```powershell
.\build.ps1            # deja dist\TaskbarMonitor.exe
.\build.ps1 -Install   # además lo instala en %LOCALAPPDATA%\Programs\TaskbarMonitor y lo abre
```

No requiere Visual Studio: usa el `csc.exe` que trae .NET Framework.

Al arrancar, la app se registra sola para la persona actual (sin permisos de administrador):

- Inicio automático con Windows.
- Acceso directo en **Inicio → Todas las aplicaciones**.
- Entrada en **Configuración → Aplicaciones instaladas**, con su desinstalador.

La primera vez se abre **Ajustes**.

## Configuración por persona

Todo queda en `%LOCALAPPDATA%\TaskbarMonitor\config.ini`. El token de Jira y la sesión de Google se guardan cifrados con DPAPI: solo ese usuario de Windows en ese equipo puede leerlos.

- **Claude Code:** el interruptor "Conectar con Claude Code" agrega hooks en `~/.claude/settings.json` sin tocar los que ya existan. Los hooks ejecutan `TaskbarMonitor.exe --claude-hook`, que guarda el estado de cada sesión en `%LOCALAPPDATA%\TaskbarMonitor\claude`. Si la app se mueve de carpeta, los hooks se reparan solos al arrancar.
- **Calendario:** cuenta de Google (ver abajo) o la dirección secreta iCal de Google Calendar.
- **Jira (Cloud):** sitio (`tuempresa` o `tuempresa.atlassian.net`), correo y [token de API](https://id.atlassian.com/manage-profile/security/api-tokens).
- **Worktrees:** la carpeta de cada repositorio principal (donde está `.git`). Sus worktrees aparecen solos, estén donde estén. También sirve una carpeta que contenga varios repositorios.

Jira se actualiza cada 5 minutos y el calendario cada 10, o al instante con el botón de actualizar de su tarjeta.

## Inicio de sesión con Google

La app usa el flujo OAuth para apps de escritorio (navegador, puerto local y PKCE), con permiso de **solo lectura** del calendario. El cliente OAuth es de Neotecnologías y tiene público **Interno**: solo pueden iniciar sesión cuentas @neotecnologias.com.

El `.exe` publicado trae el cliente incrustado. **El archivo no va en el repositorio**: para incrustarlo al compilar,
dejar `google-oauth.json` junto a `build.ps1`; también sirve ponerlo junto al `.exe` (tiene prioridad). Sin cliente,
la fila de Google en Ajustes lo indica y se puede usar la dirección iCal.

Para crear un cliente en otra organización:

1. En [Google Cloud](https://console.cloud.google.com) crear un proyecto y activar **Google Calendar API**.
2. En **Google Auth Platform**, configurar el público como **Interno**, para que solo lo usen cuentas de la organización sin revisión de Google.
3. En **Clientes**, crear un cliente de tipo **App de escritorio** y descargar el JSON como `google-oauth.json`.

## Otros modos del ejecutable

| Comando | Para qué |
|---|---|
| `TaskbarMonitor.exe` (ya abierto) | Abre Ajustes de la instancia que está corriendo |
| `--claude-hook` | Lo ejecuta Claude Code en cada evento (lee el JSON por stdin) |
| `--hooks-install [archivo]` / `--hooks-uninstall [archivo]` | Conecta o desconecta Claude Code |
| `--uninstall` | Desinstala: lo ejecuta Windows desde Aplicaciones instaladas |

La app lleva un registro en `%LOCALAPPDATA%\TaskbarMonitor\app.log`: arranque y cierre, suspensión y red, cuando Jira o el calendario fallan o se recuperan, inicio y cierre de sesión de Google, hooks de Claude Code y cualquier error inesperado (la app sigue funcionando). No guarda tokens ni contraseñas. Al pasar de 1 MB se guarda como `app.old.log`.

## Ícono

`app.ico` se genera con `tools\make_icon.cs`: compilarlo con `csc` y ejecutarlo con la ruta de salida.

## Limitaciones conocidas

- Solo usa la barra de tareas del monitor principal.
- Jira Server/Data Center no está soportado (usa la API de Jira Cloud).
- Con la dirección iCal, los eventos en zonas horarias poco comunes pueden verse corridos; con la cuenta de Google no pasa.
- Abrir una sesión concreta de Claude depende del enlace `claude://code/continue` de la app de escritorio.
- La interfaz está en español.

## Créditos

Los logos de Claude y Jira en la barra son de [Arcticons](https://github.com/Arcticons-Team/Arcticons) (CC BY-SA 4.0); el ícono de worktrees es de [Tabler Icons](https://tabler.io/icons) (MIT). Las marcas pertenecen a sus dueños.

