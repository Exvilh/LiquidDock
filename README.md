# LiquidDock

Un dock para Windows 11 inspirado en el de macOS, con vidrio *Liquid Glass* que refracta en vivo lo que hay detrás.

## Funciones

- **Liquid Glass**: captura del escritorio en tiempo real y un shader con refracción, dispersión cromática, brillo y sombra.
- **Un dock por pantalla**, sincronizados, abajo, a la izquierda o a la derecha.
- **Ampliación**, rebote al abrir apps, etiquetas y un punto por ventana abierta.
- **Miniaturas en vivo** al hacer clic en una app con varias ventanas.
- **Arrastrar** iconos para ordenarlos o quitarlos, y el separador para cambiar el tamaño.
- **Ocultación automática** que mantiene el dock visible mientras ninguna ventana lo tape.
- **Rendimiento** Automático, Calidad o Ahorro. Automático pasa a Ahorro en equipos modestos, con ahorro de batería o si las animaciones no van fluidas.
- **Actualizaciones**: cuando hay una versión nueva aparece un icono en el dock; un clic la descarga, la verifica y la instala. Si no arrancara, vuelve la anterior.
- **Ajustes del Dock**: clic derecho en el separador, o abrir el programa otra vez.

## Instalar

Descarga `LiquidDock.exe` de la [última versión](https://github.com/Exvilh/LiquidDock/releases/latest) y ábrelo. Necesita Windows 11 de 64 bits y el [runtime de escritorio de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0). El programa no está firmado, así que Windows puede mostrar un aviso la primera vez.

## Compilar

Requiere Windows 11 y el SDK de .NET 10.

```powershell
dotnet publish -c Release -p:PublishSingleFile=true -p:DebugType=none -o publicado
```

El resultado es `publicado\LiquidDock.exe`, que necesita el runtime de escritorio de .NET 10.

## Qué cambia en el sistema

- Oculta la barra de tareas de Windows mientras está abierto. Un proceso vigilante la restaura al cerrarse, aunque sea de golpe. Si alguna vez no volviera: `LiquidDock.exe --restaurar`.
- Se abre al iniciar sesión (clave `Run` del usuario). Se desactiva en los ajustes.
- Guarda la configuración y una copia del programa en `%USERPROFILE%\.liquiddock`.

Para saber si hay versiones nuevas consulta la API pública de GitHub, sin enviar datos del equipo. Se puede desactivar en los ajustes.

El dock no aparece en capturas ni grabaciones de pantalla: se excluye de ellas para poder ver lo que hay detrás del vidrio. La captura solo se usa para dibujar y no sale del equipo.

## Código

| Archivo | Contenido |
| --- | --- |
| `Hub.cs` | Un hilo por pantalla, ajustes compartidos |
| `Dock.cs` | Ventanas, entrada, menús y acciones |
| `DockView.cs` | Geometría, ampliación y dibujo |
| `DockPreview.cs` | Panel de miniaturas |
| `Renderer.cs`, `Shaders.hlsl` | Direct3D 11, captura y vidrio |
| `Icons.cs` | Iconos con forma redondeada |
| `Apps.cs`, `Taskbar.cs` | Ventanas abiertas y barra de Windows |
| `Updater.cs` | Actualización desde GitHub |
| `SettingsWindow.xaml` | Ventana de ajustes |

Proyecto independiente, sin relación con Apple. macOS es una marca de Apple Inc.
