# Estado de TaskBotBI

- Objetivo: aplicación Windows e instalador para ejecutar archivos BAT programados con la cuenta de Windows que los crea, mediante planificación propia.
- Hito actual: versión 2.0 con servicio independiente por usuario, inicio automático de Windows y ejecución manual a demanda. El usuario descartó el Programador de tareas de Windows.
- Arquitectura: C# WinForms sobre .NET Framework 4.8, motor de intervalo propio, persistencia XML individual, canal local autenticado por SID, proceso supervisado con token de mínimos privilegios, ejecución con `cmd.exe` y registro de salida.
- Instalación: ejecutable autónomo por usuario, registro SCM mediante asistente elevado, credencial administrada por Windows, herramientas administrativas protegidas en Program Files, interfaz en menú Inicio y desinstalación que conserva los datos.
- Artefactos: `dist/TaskBotBI.exe`, `dist/TaskBotBI.Admin.exe` y `dist/TaskBotBI.Setup.exe`. Compilación mediante `build.ps1`; pruebas mediante `test.ps1` y `test-service.ps1`.
- Validación: compilación, calendario, persistencia, comunicación IPC, ejecución BAT a demanda, código de salida, registros, identidad y conservación de la siguiente ocurrencia. La prueba de proceso supervisado con cuenta de mínimos privilegios pasó.
- Pendiente: validar el registro SCM con elevación real, filtrado de cuentas con privilegios adicionales, arranque tras reinicio/cierre de sesión y acceso a recursos específicos de red en el entorno de destino.
