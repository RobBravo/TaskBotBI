# TaskBotBI

TaskBotBI es una aplicación de Windows escrita en C# y WinForms para planificar y ejecutar archivos `.bat` mediante un motor propio. Compatible con Windows 10 y 11 con .NET Framework 4.8 o superior. Ambas ediciones permiten crear tareas por usuario y ejecutarlas manualmente.

## Edición PowerShell sin instalador

[TaskBotBI.PowerShell.ps1](dist/TaskBotBI.PowerShell.ps1) es una implementación independiente en PowerShell con interfaz WinForms, programación propia, ejecución manual de BAT, registros de salida y bandeja del sistema. Puede ejecutarse directamente con Windows PowerShell 5.1 cuando la política del equipo lo permite. No solicita elevación ni contiene binarios de instalación.

Desde la carpeta donde se guardó el script, ejecutar:

```powershell
powershell.exe -NoProfile -File .\TaskBotBI.PowerShell.ps1
```

El botón **Inicio automático** permite crear o retirar un acceso directo en la carpeta Inicio de Windows de la cuenta actual. La sesión debe permanecer iniciada. Los datos quedan en `%LOCALAPPDATA%\TaskBotBI\ScriptData`, separados de las ediciones compiladas. El sistema de seguridad y la política de ejecución de Windows deben permitir la ejecución del script. El código fuente está disponible para revisión y firma por el responsable de seguridad.

## Edición Bandeja (3.0)

Descargar [TaskBotBI.Tray.msi](dist/TaskBotBI.Tray.msi). Es un instalador estándar de Windows Installer con instalación individual por usuario, sin registro de servicios ni solicitud de contraseña de Windows. La [huella SHA-256](dist/TaskBotBI.Tray.msi.sha256) permite comprobar la integridad del archivo descargado.

1. Ejecutar el MSI desde la cuenta que creará las tareas.
2. Abrir **TaskBotBI Tray** desde el menú Inicio. En los siguientes inicios de sesión, Windows lo iniciará automáticamente minimizado en el área de notificación.
3. Crear tareas y utilizar **Ejecutar ahora** para probarlas. Minimizar o cerrar la ventana mantiene activo el motor. El icono de la bandeja permite abrir la ventana o salir de la aplicación.

Esta edición requiere que la sesión permanezca iniciada. Puede ejecutar tareas aun cuando la pantalla esté bloqueada. Durante un cierre de sesión o apagado, las tareas pendientes esperan hasta que vuelva a iniciar sesión.

La configuración y los registros se guardan en `%LOCALAPPDATA%\TaskBotBI\Data`. Si instaló la edición Servicio, desinstálela primero para evitar que ambos motores administren las mismas tareas. Si Windows solicita reiniciar el equipo, complete el reinicio antes de abrir la edición Bandeja. Salga de TaskBotBI desde su icono antes de actualizar o desinstalar la aplicación. Los datos se conservan al desinstalar cualquiera de las ediciones.

El MSI utiliza las funciones estándar de Windows Installer para copiar la aplicación, crear el acceso directo del menú Inicio y registrar su inicio automático. No contiene un ejecutable de instalación personalizado. Los binarios aún carecen de firma Authenticode, y las detecciones incorrectas de antivirus deben remitirse al proveedor correspondiente para su análisis.

## Edición Servicio (2.0)

1. Descargar [TaskBotBI.Setup.exe](dist/TaskBotBI.Setup.exe) y ejecutarlo desde la cuenta de Windows que utilizará las tareas.
2. Confirmar la solicitud de elevación de Windows y proporcionar la contraseña de la cuenta que ejecutará el servicio. Debe usarse la contraseña de Windows, no el PIN de Windows Hello.
3. Cuando el instalador confirme la conexión con el servicio, abrir TaskBotBI.
4. Para otro usuario de Windows, repetir la instalación desde su cuenta.

El instalador registra un servicio `TaskBotBI-<SID>` independiente por cuenta, con inicio automático retrasado y recuperación ante fallos. Windows administra la credencial del servicio. Los scripts se ejecutan con la identidad de esa cuenta y sin privilegios administrativos habilitados. La instalación inicial, las actualizaciones del servicio y la desinstalación requieren permisos administrativos. La interfaz de administración puede abrirse normalmente desde el menú Inicio o el icono de notificación.

Si cambia la contraseña de Windows, ejecutar nuevamente el instalador para actualizar las credenciales del servicio. Si una directiva corporativa impide el inicio de sesión como servicio, el administrador de Windows debe habilitarlo para la cuenta correspondiente.

Para desinstalar, buscar TaskBotBI en Aplicaciones instaladas. Cerrar primero la interfaz desde el icono de notificación. El servicio se detiene y se elimina, y las tareas y registros se conservan. El asistente administrativo protegido puede quedar pendiente de eliminación hasta el próximo reinicio.

## Programar tareas

En **Nueva tarea**, indicar nombre, ruta absoluta del BAT y fecha/hora inicial. Seleccionar una ejecución única o la repetición cada cierto número de minutos, horas, días o semanas. La carpeta de trabajo es opcional. Se puede ejecutar manualmente, editar, pausar, eliminar o ver el registro de la última ejecución.

En ambas ediciones las tareas se ejecutan en segundo plano con la identidad de la cuenta de Windows. La edición Bandeja requiere una sesión iniciada y la edición Servicio también funciona con la sesión cerrada. El equipo debe permanecer encendido.

**Prueba manual:** seleccionar la tarea y pulsar **Ejecutar ahora**. El motor ejecutará el BAT inmediatamente con las mismas condiciones que una ejecución programada. La próxima ocurrencia se conserva, salvo que coincida con una ejecución activa. En **Ver registro** se puede consultar la salida, y en la columna Estado se muestra el código de salida.

- Para carpetas de red, usar rutas UNC como `\\servidor\carpeta\proceso.bat`. Las unidades mapeadas de una sesión interactiva pueden no estar visibles en el servicio.
- Para scripts Python, utilizar el ejecutable Python del entorno apropiado dentro del BAT, idealmente mediante su ruta absoluta.
- Para autenticación integrada de SQL Server, utilizar una conexión que habilite la autenticación de Windows (por ejemplo `Trusted_Connection=yes` cuando corresponda al controlador utilizado).
- Si un BAT reside en una ruta UNC y utiliza rutas relativas, puede comenzar con `pushd "%~dp0"`, finalizar con `popd` y preservar su código de salida.

Ejemplo de archivo BAT:

```bat
@echo off
"C:\Python312\python.exe" "C:\BI\procesar.py"
exit /b %errorlevel%
```

## Comportamiento del motor

- Cada cuenta tiene su configuración y registros en `%LOCALAPPDATA%\TaskBotBI\Data`.
- El servicio se inicia con Windows y funciona independientemente de la interfaz gráfica y la sesión interactiva.
- Una tarea vencida durante suspensión o ausencia del motor se ejecuta una vez cuando vuelve a estar disponible. Las ocurrencias anteriores se omiten.
- Durante una ejecución se omiten las ocurrencias siguientes de esa misma tarea. Otras tareas pueden ejecutarse simultáneamente.
- La ocurrencia se registra antes del lanzamiento para reducir la posibilidad de duplicación tras un cierre inesperado. Una ejecución interrumpida se identifica al reiniciar. Los scripts deben diseñarse para recuperación segura tras una interrupción.
- Se registra el código de salida y las salidas estándar de cada BAT. El servicio agrupa el motor y sus procesos secundarios para terminarlos cuando el servicio se detiene. Los BAT deben evitar cuadros de diálogo o solicitudes de entrada interactiva.
- Cada servicio tiene su propio motor de tareas. La interfaz utiliza un canal local autenticado por la identidad del propietario para administrarlo.

## Compilación y pruebas

Para compilar la edición Bandeja con PowerShell y el paquete de desarrollo .NET Framework 4.8 instalado:

```powershell
.\build-tray.ps1
.\build-msi.ps1
.\test-tray.ps1
.\tests\VerifyMsi.ps1
```

La compilación genera `dist/TaskBotBI.Tray.exe` y `dist/TaskBotBI.Tray.msi`. El MSI contiene la aplicación en un gabinete estándar de Windows Installer.

Para compilar la edición Servicio:

```powershell
.\build.ps1
.\test.ps1
.\test-service.ps1
.\test-service.ps1 -Restricted
```

La compilación genera `dist/TaskBotBI.exe`, `dist/TaskBotBI.Admin.exe` y `dist/TaskBotBI.Setup.exe`. El instalador incorpora los componentes como recursos y funciona sin descargas adicionales. El binario no está firmado digitalmente; Windows puede mostrar un aviso de editor desconocido.

Las pruebas validan cálculos de frecuencia, persistencia, comunicación entre procesos, ejecución a demanda de un BAT con la identidad de Windows, captura de salida y código de retorno, y conservación de la próxima ocurrencia. `-Restricted` prueba el lanzamiento supervisado con un token de mínimos privilegios.

La prueba integral de instalación en el Administrador de servicios de Windows, la creación de tokens a partir de cuentas con privilegios adicionales, el reinicio con sesión cerrada y las conexiones a los recursos específicos de red y bases de datos requieren el entorno Windows de destino con autorización administrativa.
