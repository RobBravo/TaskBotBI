# TaskBotBI

TaskBotBI es una aplicación de Windows escrita en C# y WinForms para planificar y ejecutar archivos `.bat` mediante un servicio de Windows y un motor propio. Compatible con Windows 10 y 11 con .NET Framework 4.8 o superior.

## Instalación

1. Descargar [TaskBotBI.Setup.exe](dist/TaskBotBI.Setup.exe) y ejecutarlo desde la cuenta de Windows que utilizará las tareas.
2. Confirmar la solicitud de elevación de Windows y proporcionar la contraseña de la cuenta que ejecutará el servicio. Debe usarse la contraseña de Windows, no el PIN de Windows Hello.
3. Cuando el instalador confirme la conexión con el servicio, abrir TaskBotBI.
4. Para otro usuario de Windows, repetir la instalación desde su cuenta.

El instalador registra un servicio `TaskBotBI-<SID>` independiente por cuenta, con inicio automático retrasado y recuperación ante fallos. Windows administra la credencial del servicio. Los scripts se ejecutan con la identidad de esa cuenta y sin privilegios administrativos habilitados. La instalación inicial, las actualizaciones del servicio y la desinstalación requieren permisos administrativos. La interfaz de administración puede abrirse normalmente desde el menú Inicio o el icono de notificación.

Si cambia la contraseña de Windows, ejecutar nuevamente el instalador para actualizar las credenciales del servicio. Si una directiva corporativa impide el inicio de sesión como servicio, el administrador de Windows debe habilitarlo para la cuenta correspondiente.

Para desinstalar, buscar TaskBotBI en Aplicaciones instaladas. Cerrar primero la interfaz desde el icono de notificación. El servicio se detiene y se elimina, y las tareas y registros se conservan. El asistente administrativo protegido puede quedar pendiente de eliminación hasta el próximo reinicio.

## Programar tareas

En **Nueva tarea**, indicar nombre, ruta absoluta del BAT y fecha/hora inicial. Seleccionar una ejecución única o la repetición cada cierto número de minutos, horas, días o semanas. La carpeta de trabajo es opcional. Se puede ejecutar manualmente, editar, pausar, eliminar o ver el registro de la última ejecución.

Las tareas se ejecutan en segundo plano con la identidad de la cuenta registrada en el servicio, incluso cuando el usuario cierra sesión. El equipo debe permanecer encendido.

**Prueba manual:** seleccionar la tarea y pulsar **Ejecutar ahora**. El servicio ejecutará el BAT inmediatamente con las mismas condiciones que una ejecución programada. La próxima ocurrencia se conserva, salvo que coincida con una ejecución activa. En **Ver registro** se puede consultar la salida, y en la columna Estado se muestra el código de salida.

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

Con PowerShell y el paquete de desarrollo .NET Framework 4.8 instalado:

```powershell
.\build.ps1
.\test.ps1
.\test-service.ps1
.\test-service.ps1 -Restricted
```

La compilación genera `dist/TaskBotBI.exe`, `dist/TaskBotBI.Admin.exe` y `dist/TaskBotBI.Setup.exe`. El instalador incorpora los componentes como recursos y funciona sin descargas adicionales. El binario no está firmado digitalmente; Windows puede mostrar un aviso de editor desconocido.

Las pruebas validan cálculos de frecuencia, persistencia, comunicación entre procesos, ejecución a demanda de un BAT con la identidad de Windows, captura de salida y código de retorno, y conservación de la próxima ocurrencia. `-Restricted` prueba el lanzamiento supervisado con un token de mínimos privilegios.

La prueba integral de instalación en el Administrador de servicios de Windows, la creación de tokens a partir de cuentas con privilegios adicionales, el reinicio con sesión cerrada y las conexiones a los recursos específicos de red y bases de datos requieren el entorno Windows de destino con autorización administrativa.
