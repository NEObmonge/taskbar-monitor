# TaskBar Monitor

Widget para la barra de tareas de Windows 11 (y 10) que se ve como los íconos nativos: barras de CPU y RAM, y
indicadores que aparecen solo cuando hay algo que mostrar.

| Indicador | Qué muestra en su panel | Botón del encabezado |
|---|---|---|
| Neotecnologías | El isotipo de Neo, siempre a la izquierda de todo, en el tono del texto de Windows (claro u oscuro). No tiene panel: el clic abre los ajustes (es el único lugar desde donde se abren). | — |
| CPU y RAM | Dos columnas verticales, sin texto (a la izquierda la CPU, a la derecha la memoria), medidas como el Administrador de tareas; los porcentajes, en el tooltip. No tiene panel: el clic abre el Administrador de tareas. | — |
| Jira | Tus tickets abiertos. Desde su menú se elige cómo agruparlos y ordenarlos y qué campos mostrar (principal, proyecto, fecha de ventana, prioridad y orden de atención); clic en un ticket lo abre, clic en la clave la copia, clic derecho muestra sus acciones, y manteniéndolo pulsado se reordena. La lupa busca por clave o texto en tus tickets y en todo Jira (Enter abre el primero; se mantiene al cerrar el panel, y la borran Esc o la ×). | Tablero: la dirección configurada (o tus tickets) |
| Git | Una sección por repositorio, con su carpeta principal y sus worktrees (se detectan solos). Cada worktree se abre en GitHub Desktop (o su carpeta, según Ajustes) y su menú ⋯ tiene más opciones. | GitHub Desktop |
| Calendario | Siempre al final. Muestra el nombre de la reunión en curso, o el de la próxima con los minutos que faltan (desde una hora antes). A la hora de cada recordatorio del evento y al empezar sale un aviso sobre la barra, con el botón para unirse; en el panel, los días de la semana o el mes, lo que está en curso, los eventos de todo el día y las reuniones, con las que se cruzan marcadas. Desde los tres puntos de cada una se copia el enlace, se abre en Google Calendar o se ven los participantes según lo que respondieron, y las invitaciones se responden con su botón, que toma el color de la respuesta. | Unirse a la reunión (o Google Calendar) |

Al pasar el mouse por un indicador aparece su nombre. Con un clic se abre su panel pegado al borde izquierdo de la
pantalla, de arriba abajo, como el de Widgets de Windows; otro clic en el mismo indicador lo cierra y uno en otro indicador cambia
el contenido. El botón de fijar, junto al título, lo deja abierto y las demás ventanas le hacen lugar. Sin fijar, también se cierra con un clic fuera, con Esc o cuando otra ventana pasa al frente (por ejemplo, al abrir
un ticket). Muestra todo, sin límite de filas (todos los tickets, worktrees y reuniones); si no
cabe, se desplaza con la rueda del mouse.

El logo de Neo, a la izquierda, abre **Ajustes** (solo desde ahí), donde cada persona configura lo suyo. Todo se aplica al momento.
Para moverlo, arrastrarlo a lo largo de la barra de tareas: la posición se recuerda. Los íconos llevan un espaciado
con 10 px a cada lado.

## Instalar

1. Descargar `TaskbarMonitor.exe` de la [última versión](https://github.com/NEObmonge/taskbar-monitor/releases/latest).
2. Abrirlo. Si Windows muestra "Windows protegió su PC", tocar **Más información → Ejecutar de todas formas**
   (la app no está firmada).
3. La app se instala sola para tu usuario, sin permisos de administrador, y abre **Ajustes** para configurar lo tuyo.

Para desinstalarla: **Configuración → Aplicaciones instaladas → TaskBar Monitor → Desinstalar**.

Las versiones nuevas llegan solas: la app revisa los releases de GitHub al abrir y cada 6 horas, y si hay una nueva muestra un ícono de descarga en el taskbar para actualizar con un clic. Antes de instalarla comprueba que haya llegado completa, que sea la que publicó GitHub y que traiga la versión anunciada. En **Ajustes → General** se puede buscar a mano y también exportar o importar las preferencias (sin tokens ni sesiones) para pasárselas a otra persona. Si lo importado trae otro sitio de Jira, se borra el token guardado y hay que poner el de ese sitio.

## Capturas

Las dibuja la misma app con datos inventados: `.\build.ps1 -Screenshots` las rehace.

**Barra de tareas** (claro y oscuro): el logo de Neo, CPU y RAM, Jira, Git y la próxima reunión.

![Barra de tareas, tema claro](docs/screenshots/taskbar-claro.png)
![Barra de tareas, tema oscuro](docs/screenshots/taskbar-oscuro.png)

| | Claro | Oscuro |
|---|---|---|
| Jira | ![](docs/screenshots/panel-jira.png) | ![](docs/screenshots/panel-jira-oscuro.png) |
| Calendario | ![](docs/screenshots/panel-calendario.png) | ![](docs/screenshots/panel-calendario-oscuro.png) |
| Git | ![](docs/screenshots/panel-repositorios.png) | ![](docs/screenshots/panel-repositorios-oscuro.png) |

## Requisitos

- Windows 10 u 11.
- .NET Framework 4.8 (viene con Windows).
- Opcional: `git` en el PATH para el indicador de worktrees.

## Compilar y desarrollar

```powershell
.\build.ps1            # deja dist\TaskbarMonitor.exe
.\build.ps1 -Dev       # cierra la original y abre la versión de desarrollo
.\build.ps1 -Original  # cierra la de desarrollo y vuelve a abrir la original
.\build.ps1 -Test      # compila y corre las pruebas de tests\ (sin abrir la app)
```

La **original** es la instalada desde los releases y no se toca al programar. La de **desarrollo** (`dist\TaskbarMonitorDev.exe`) guarda sus ajustes aparte, en `%LOCALAPPDATA%\TaskbarMonitor-dev` (la primera vez, copiados de la original), y no se instala, no se registra en Windows ni se actualiza sola. Nunca corren las dos a la vez.

Para publicar una versión: subir el número en `src\Program.cs`, compilar con `.\build.ps1` y crear en GitHub el release `vX.Y.Z` con `dist\TaskbarMonitor.exe`.

No requiere Visual Studio: usa el `csc.exe` que trae .NET Framework.

Al arrancar, la app se registra sola para la persona actual (sin permisos de administrador):

- Inicio automático con Windows.
- Acceso directo en **Inicio → Todas las aplicaciones**.
- Entrada en **Configuración → Aplicaciones instaladas**, con su desinstalador.

La primera vez se abre **Ajustes**.

## Configuración por persona

Todo queda en `%LOCALAPPDATA%\TaskbarMonitor\config.ini`. El token de Jira y la sesión de Google se guardan cifrados con DPAPI: solo ese usuario de Windows en ese equipo puede leerlos.

- **Calendario:** cuenta de Google (ver abajo) o la dirección secreta iCal de Google Calendar.
- **Jira (Cloud):** sitio (`tuempresa` o `tuempresa.atlassian.net`; el token solo se manda a direcciones `.atlassian.net`), correo y [token de API](https://id.atlassian.com/manage-profile/security/api-tokens).
- **Git:** cada repositorio que quieras seguir. Sus worktrees se detectan solos, estén donde estén.

Jira se actualiza cada 5 minutos, el calendario cada 10 y Git cada 2 (cada 15 segundos con su panel abierto), o al instante con el botón de actualizar de su panel. Si algo falla se repite solo, cada vez con más espera, y mientras tanto se siguen viendo los últimos tickets.

## Inicio de sesión con Google

La app usa el flujo OAuth para apps de escritorio (navegador, puerto local y PKCE), con permiso para ver el calendario, responder invitaciones y ver los nombres de la gente de la empresa. El cliente OAuth es de Neotecnologías y tiene público **Interno**: solo pueden iniciar sesión cuentas @neotecnologias.com.

El `.exe` publicado trae el cliente incrustado. **El archivo no va en el repositorio**: para incrustarlo al compilar,
dejar `google-oauth.json` junto a `build.ps1`; también sirve ponerlo junto al `.exe` (tiene prioridad). Sin cliente,
la fila de Google en Ajustes lo indica y se puede usar la dirección iCal.

Para crear un cliente en otra organización:

1. En [Google Cloud](https://console.cloud.google.com) crear un proyecto y activar **Google Calendar API** y **People API** (la segunda, para los nombres).
2. En **Google Auth Platform**, configurar el público como **Interno**, para que solo lo usen cuentas de la organización sin revisión de Google.
3. En **Clientes**, crear un cliente de tipo **App de escritorio** y descargar el JSON como `google-oauth.json`.

Al iniciar sesión se piden todos los permisos juntos: ver el calendario (`calendar.readonly`), responder invitaciones (`calendar.events`) y ver los nombres de la gente de la empresa (`directory.readonly`). Los dos últimos se pueden desmarcar en la pantalla de Google y dar después desde el calendario.

## Otros modos del ejecutable

| Comando | Para qué |
|---|---|
| `TaskbarMonitor.exe` (ya abierto) | Abre Ajustes de la instancia que está corriendo |
| `--exit` | Cierra la que está corriendo |
| `--uninstall` | Desinstala: lo ejecuta Windows desde Aplicaciones instaladas |

La app lleva un registro en `%LOCALAPPDATA%\TaskbarMonitor\app.log`: arranque y cierre, suspensión y red, cuando Jira o el calendario fallan o se recuperan, inicio y cierre de sesión de Google y cualquier error inesperado (la app sigue funcionando). No guarda tokens ni contraseñas. Al pasar de 1 MB se guarda como `app.old.log`.

## Ícono

`app.ico` se genera con `tools\make_icon.cs`: compilarlo con `csc` junto con `src\Logos.cs` y `src\Format.cs`, y ejecutarlo con la ruta de salida.

## Limitaciones conocidas

- Solo usa la barra de tareas del monitor principal.
- Jira Server/Data Center no está soportado (usa la API de Jira Cloud).
- Con la dirección iCal, los eventos en zonas horarias que Windows no reconoce se toman como hora local; con la cuenta de Google no pasa.
- La interfaz está en español.

## Créditos

Los logos de Jira y Claude son de [Arcticons](https://github.com/Arcticons-Team/Arcticons) (CC BY-SA 4.0); el ícono de worktrees es de [Tabler Icons](https://tabler.io/icons) (MIT) y el de repositorio, de [Octicons](https://github.com/primer/octicons) (MIT). Las marcas pertenecen a sus dueños.

