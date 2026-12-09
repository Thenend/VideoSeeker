# VideoSeeker

[English](README.md) · **Español**

Reproductor de vídeo ligero para Windows, pensado para revisar al detalle grabaciones, gameplays, animaciones o cualquier vídeo que quieras examinar frame a frame. Arranca rápido, reproduce los formatos habituales sin instalar códecs y te deja moverte por el vídeo con agilidad: frame a frame al instante en los dos sentidos, línea de tiempo con zoom, bookmarks de regiones y dos vídeos lado a lado para compararlos.

<a href="https://apps.microsoft.com/detail/9N1XLG37QHWQ?mode=direct"><img src="https://get.microsoft.com/images/es%20dark.svg" alt="Descárgalo de Microsoft" width="200"></a>

Gratis y de código abierto (GPL v3). Sin anuncios, sin cuentas y sin recogida de datos.

## Funciones

**Reproducción**
- Reproduce MKV, MP4, AVI, MOV, WebM y otros archivos habituales con vídeo H.264, HEVC, AV1 o VP9 y audio AAC, AC3, DTS y similares, sin instalar nada más. Varias pistas de audio y subtítulos, con un idioma preferido para cada una.
- Velocidad de −20× a 20× (negativa, marcha atrás), con el botón de velocidad, con la rueda del ratón sobre el vídeo o con J / K / L.
- Bucles separados para el vídeo entero y para el tramo ampliado.
- Pantalla completa sin interfaz: los controles aparecen al llevar el ratón abajo, o se quedan fijos con Tab.
- Atrás y adelante por los vídeos que has abierto, como en las pestañas del navegador: flechas junto a *Abrir vídeo*, botones laterales del ratón o teclas del navegador. Cada vídeo vuelve a abrirse donde lo dejaste.

**Explorador de carpetas**
- Ctrl + E abre arriba, a lo ancho de la ventana, una tira con las subcarpetas y los vídeos de la carpeta del vídeo abierto, los más recientes primero (o por nombre o tamaño). Un clic en uno lo reproduce; se desplaza con la rueda o arrastrando con el botón central; Ctrl + Re Pág / Av Pág van al vídeo anterior / siguiente de la carpeta, también con la tira cerrada.
- Miniaturas que enseñan algo, no el primer frame: VideoSeeker mira varios frames de cada vídeo y descarta los negros, blancos o planos. Se hacen en segundo plano a la mínima prioridad, sin afectar a la reproducción, y se guardan para la próxima vez.
- Cada tarjeta enseña la duración, hasta dónde lo viste y cuántos bookmarks tiene; el vídeo abierto va recuadrado. Arrastra una tarjeta a la ventana para comparar, o usa el botón derecho para comparar, copiar el archivo o mostrarlo en el Explorador.
- Mueve el ratón por una miniatura para echar un vistazo al vídeo: diez frames del principio al final, cada uno con su instante, que se hacen la primera vez y se guardan.
- Elige tú la miniatura de un vídeo: botón derecho en la imagen y *Usar este frame como miniatura del vídeo*. Se mantiene aunque renombres o muevas el archivo.
- Un buscador para filtrar la carpeta por nombre y un desplegable con tus unidades y carpetas recientes (quita una con su ×).

**Inspección frame a frame**
- ↑ / ↓ (o `,` / `.`) avanzan o retroceden un frame al instante: los frames cercanos se guardan en una caché en la tarjeta gráfica, así que ir hacia atrás no espera al decodificador.
- Arrastrar sobre la imagen recorre el vídeo frame a frame. Al arrastrar la barra se ve siempre el frame exacto, también en archivos 4K pesados.
- Número de frame y tiempo exactos, como `01:23.456` o como timecode `hh:mm:ss:ff`.
- Al pasar el ratón por cualquiera de las barras se ve una miniatura del frame de ese punto sin ir a él.
- Ctrl + rueda sobre la imagen (o la rueda con el botón central pulsado) la amplía alrededor del cursor, hasta ver los píxeles; Ctrl + arrastrar o arrastrar con el botón central la mueve. La vista se queda al reproducir, pausar o ir frame a frame, un minimapa enseña dónde estás y Ctrl + 0 vuelve a la imagen entera.

**Barra de zoom**
- Arrastra con el botón derecho sobre la barra (o pulsa Z, o Ctrl + rueda) para abrir una segunda barra con solo ese tramo y una marca por cada frame.
- Ajusta el tramo al frame exacto con I / O, mide su duración en segundos y frames y repítelo en bucle fluido desde la caché (Shift + R).
- Si quieres, la barra de zoom se llena con una tira de miniaturas de los frames del tramo.

**Bookmarks**
- Cada bookmark es una región con nombre (desde un solo frame). B crea uno con el tramo ampliado o con el frame actual; luego se ajusta arrastrando sus extremos en cualquiera de las barras.
- Ponle una etiqueta (con su nombre y su color) o solo un color, para distinguirlos de un vistazo. En el panel se filtra y se busca por etiqueta.
- Panel de bookmarks (Ctrl + B) con miniaturas y buscador, de este vídeo o de todos; las teclas 1–9 y 0 saltan a los diez primeros, y `[` y `]` al anterior y al siguiente.
- Colecciones: conjuntos separados de bookmarks (por ejemplo *Trabajo* y *Personal*), que se cambian desde el panel.
- Compártelos: exporta los bookmarks de un vídeo junto a él, o una colección entera, y arrastra el archivo sobre otro VideoSeeker para mezclarlos.
- Deshacer y rehacer de toda la app (Ctrl + Z / Ctrl + Y), también lo que se cambió en otros vídeos.

**Comparar dos vídeos**
- Arrastra un segundo vídeo a un borde de la ventana (o pulsa Ctrl + Shift + O) y se abre junto al primero. También se puede comparar con otra parte del mismo vídeo o con un bookmark.
- Cada vídeo tiene su barra y sus controles justo debajo: siempre se ve qué barra mueve qué vídeo.
- Sincronízalos (Ctrl + L) y se mueven juntos frame a frame, también reproduciendo y aunque tengan distintos fps. Con Alt pulsado se mueve solo uno.
- Cortinilla (W): los dos vídeos en el mismo sitio, con una línea que se arrastra para ver más de uno o de otro.
- Exporta un clip de los dos vídeos, lado a lado, en un solo MP4.

**Exportar clips**
- Ctrl + M exporta el tramo ampliado o un bookmark como clip, en segundo plano: original exacto (mismo códec, cortado en el frame exacto), copia directa sin recodificar (instantánea, empieza en un keyframe) o MP4 ligero para compartir.
- *A otra velocidad…*: cámara lenta o rápida, con una vista previa pequeña en bucle, con sonido o sin él (el sonido mantiene su tono). Solo frames reales, sin inventar ninguno.

**Y además**
- Interfaz en español, inglés, francés, alemán, italiano y portugués de Brasil. Por defecto, en el idioma de Windows; se cambia en Ajustes → General → Idioma.
- Ventana de ajustes (Ctrl + ,) con los saltos, qué hace la rueda, el formato del tiempo, el color de los bookmarks, los idiomas preferidos, la memoria de la caché de frames, la decodificación por hardware, el tamaño de los clips y la carpeta de datos. Cada cambio se aplica al momento.
- Se puede poner como reproductor de vídeo predeterminado desde los ajustes, sin permisos de administrador.

## Descargar

- **Microsoft Store** (recomendado): [VideoSeeker en la Microsoft Store](https://apps.microsoft.com/detail/9N1XLG37QHWQ). Se instala y se actualiza solo. Instalado desde la Store, VideoSeeker pregunta una vez, el quinto día que abres un vídeo con él, si quieres valorarlo, con el cuadro de la propia Store.
- **Zip portable**: en la [página de versiones](https://github.com/Thenend/VideoSeeker/releases/latest). Descomprímelo y abre `VideoSeeker.exe`: no se instala ni pide permisos de administrador. Si Windows avisa al abrirlo («Windows protegió su PC»), pulsa «Más información» → «Ejecutar de todas formas». El zip puede ser más antiguo que la versión de la Store.

Requisitos: Windows 10 u 11 de 64 bits y una tarjeta gráfica con DirectX 11 (cualquier Intel, AMD o NVIDIA de los últimos años).

## Teclado y ratón

| Acción | Tecla / ratón |
| --- | --- |
| Reproducir / pausar | Espacio, K, clic en el vídeo |
| Frame siguiente / anterior | ↑ / ↓, `.` / `,`, o arrastrar a derecha / izquierda sobre la imagen |
| Saltar 5 s (Shift: 1 s, Alt: 30 s) | ← / →, rueda sobre la barra principal |
| Marcha atrás / más rápido / pausa | J / L / K (con K pulsada, J o L van frame a frame) |
| Velocidad | Rueda sobre el vídeo o el botón de velocidad; clic central vuelve a 1× |
| Principio / último frame | Inicio / Fin |
| Pantalla completa | F, Enter, doble clic en el vídeo (Esc para salir; Tab fija los controles) |
| Silenciar · pista de audio · subtítulos | M · A · S |
| Abrir un vídeo | Ctrl + O, o arrastrarlo a la ventana |
| Atrás / adelante por los vídeos abiertos | Botones laterales del ratón, o las flechas junto a *Abrir vídeo* |
| Explorador de carpetas · vídeo anterior / siguiente de la carpeta | Ctrl + E · Ctrl + Re Pág / Av Pág |
| En el explorador de carpetas: carpeta de arriba · releer · buscar | Retroceso o Alt + ↑ · F5 · Ctrl + F |
| Ampliar un tramo | Arrastrar con el botón derecho en una barra, Z (±5 s), Ctrl + rueda en una barra |
| Ampliar la imagen · moverla · imagen entera · tamaño real | Ctrl + rueda sobre la imagen, rueda con el botón central pulsado (o Ctrl + + / −) · Ctrl + arrastrar o arrastrar con el botón central · Ctrl + 0 · Ctrl + 1 |
| Inicio / fin del tramo en el frame actual | I / O (Shift + I / O van a ellos; Alt + X lo quita) |
| Bucle del vídeo · bucle del tramo | R · Shift + R |
| Nuevo bookmark | B |
| Renombrar · borrar · deshacer · rehacer | F2 · Supr · Ctrl + Z · Ctrl + Y |
| Ir a un bookmark | 1–9, 0 · `[` / `]` (o Re Pág / Av Pág) |
| Panel de bookmarks · buscar | Ctrl + B · Ctrl + F |
| Ocultar las marcas de los bookmarks | Ctrl + Shift + B |
| Etiqueta al bookmark seleccionado | Alt + 1–9 |
| Exportar clip · clip de los dos vídeos | Ctrl + M · Ctrl + Shift + M |
| Comparar con otro vídeo · sincronizar · cortinilla | Ctrl + Shift + O · Ctrl + L · W |
| Ajustes | Ctrl + , |

## Tus datos

Los ajustes, los bookmarks y la posición de cada vídeo se guardan en archivos JSON solo en tu PC: en una carpeta `data` junto al programa en la versión portable, o en la carpeta propia de la app si se instaló desde la Store. En Ajustes → General se ve dónde está y se puede cambiar. VideoSeeker no se conecta a internet por su cuenta; ver la [política de privacidad](https://thenend.github.io/VideoSeeker/privacidad/).

## Compilar

Requisitos: Windows 10/11 x64 y el .NET SDK 10. No hace falta Visual Studio.

```powershell
pwsh scripts/fetch-deps.ps1                                  # descarga libmpv y FFmpeg en deps/
dotnet publish src/VideoSeeker.App -c Release -o out/app     # compila con ReadyToRun
out/app/VideoSeeker.exe "ruta\al\video.mkv"
```

Paquetes:

```powershell
pwsh scripts/make-portable.ps1     # out/dist/VideoSeeker-<fecha>-<commit>-win-x64.zip (autocontenido)
pwsh scripts/make-msix.ps1         # out/msix/VideoSeeker-<versión>-x64.msix (lo firma la Store)
```

Autopruebas: `pwsh scripts/selftest.ps1` compila en `out\selftest` y lanza las pruebas integradas de la app con sus propios datos de prueba (`-Full`, todas). Mientras duran abren una ventana en el escritorio.

Las notas de desarrollo ([docs/STATUS.md](docs/STATUS.md), [docs/PLAN.md](docs/PLAN.md)) y los comentarios del código están en español.

## Colaborar

Los avisos de fallos, las ideas y los pull requests son bienvenidos. Lee [CONTRIBUTING.md](CONTRIBUTING.md), que incluye además una pequeña petición si haces un fork.

## Apoyar

VideoSeeker es gratis. Si te resulta útil, puedes apoyarlo con el botón **Apoyar** que hay abajo en Ajustes o con el botón **Sponsor** de esta página. Los dos llevan a la [página de apoyo](https://thenend.github.io/VideoSeeker/apoyar/).

## Licencia

VideoSeeker es software libre: puedes usarlo, copiarlo, modificarlo y redistribuirlo bajo los términos de la [GNU GPL v3](LICENSE) o posterior. Usa [mpv](https://mpv.io) y [FFmpeg](https://ffmpeg.org), que también son GPL; los componentes de terceros están en [scripts/portable/LICENSES.txt](scripts/portable/LICENSES.txt).
