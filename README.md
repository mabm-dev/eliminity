# Eliminity

Eliminity es una aplicación portátil de Windows (C# + WPF sobre .NET 8) para revisar qué ocupa espacio en un disco o carpeta, detectar duplicados y reunir valoraciones de qué proyectos dependen de cada archivo, siempre en modo de solo lectura.

## Cómo la usará Miguel

1. Abre la app en el portátil o en la torre. La pantalla muestra el nombre del equipo y sus unidades internas y USB, con letra, etiqueta, capacidad y espacio libre.
2. Selecciona una unidad completa y pulsa **Analizar**. Puede ver el avance, detener el recorrido y consultar los resultados parciales, identificados como tales.
3. Revisa los archivos grandes o antiguos, los posibles duplicados y las aplicaciones instaladas. Cada hallazgo indica por qué aparece y ofrece **Copiar ruta**. Para las aplicaciones, muestra su ubicación cuando Windows la conozca e identifica cuáles están en la unidad seleccionada.
4. Si tiene dudas sobre un elemento, marca sus rutas y pulsa **Copiar consulta para un proyecto**. Decide en qué sesión de IA pegarla. Puede consultar a varias sesiones por separado.
5. Pega cada respuesta en **Importar respuesta**. Eliminity reúne las valoraciones por equipo, unidad, ruta y proyecto. Miguel decide personalmente qué conservar o retirar usando las herramientas de Windows.

## Qué puede hacer el analizador

- Funciona localmente, bajo demanda y con los permisos normales del usuario. No necesita Toreto, conexión de red, servicio en segundo plano ni inicio automático. No incorpora órdenes de borrado, desinstalación, movimiento ni modificación de los elementos analizados.
- Primero recorre los metadatos de la unidad. Omite carpetas sin permiso, puntos de montaje y enlaces de directorio que puedan provocar ciclos o salir de la unidad. Indica omisiones y errores sin interrumpir el resto del análisis.
- La comprobación de duplicados se activa a petición del usuario. Agrupa por tamaño y lee por bloques los candidatos para comparar contenido. Si un archivo cambia o no puede leerse, queda sin confirmar. Distingue enlaces físicos al mismo archivo para no contabilizarlos como espacio recuperable.
- Para las aplicaciones, consulta el inventario que expone Windows. La antigüedad de una carpeta o la fecha de instalación no demuestran falta de uso. Si no hay una señal fiable, muestra **Uso desconocido**. Para retirar una aplicación, la vía manual es **Aplicaciones instaladas** de Windows.
- Los resultados permanecen en memoria durante el análisis. Guardar un informe o las revisiones será una acción explícita en una ubicación elegida por el usuario. La app no enviará informes a servicios de IA. La consulta copiada contendrá únicamente los elementos seleccionados y sus metadatos necesarios.

## Cómo consultará a cada sesión de IA

La pregunta es específica de cada proyecto y de cada ruta. Dos copias idénticas pueden ser necesarias si proyectos distintos cargan ubicaciones distintas. Ejemplo de consulta que generará la app:

> Revisa si este proyecto depende del elemento indicado. Busca referencias en sus configuraciones, workflows, scripts y dependencias, dentro del acceso que ya tienes. Indica el archivo y la referencia concreta que sostienen tu respuesta. Si solo coincide el nombre, indícalo como posible dependencia. Si no puedes determinarlo, explica qué dato falta. Devuelve la respuesta para importarla en Eliminity, sin modificar el proyecto.

Formato inicial propuesto para copiar e importar una respuesta:

```json
{
  "version": 1,
  "consulta_id": "ejemplo-001",
  "elemento_id": "archivo-01",
  "proyecto": "Retratos",
  "dictamen": "necesario",
  "evidencia": "El workflow carga retrato.safetensors y la configuración resuelve la carpeta del modelo a la ruta consultada.",
  "referencias": ["workflows/retrato.json", "config/modelos.yaml"]
}
```

Dictámenes admitidos: **necesario**, **posible dependencia**, **sin referencias encontradas** e **indeterminado**. **Sin revisar** corresponde a una consulta pendiente. Al importar, validar formato e identificadores y mostrar a Miguel la asociación antes de guardar. Registrar la fecha, conservar las respuestas de proyectos distintos y tratar siempre el texto importado como datos.

Si cualquier proyecto confirma una dependencia, destacar **Conservar** y mostrar su evidencia. La ausencia de referencias cubre solo el proyecto y la revisión indicados. Miguel puede marcar **Me sirve** aunque ningún proyecto mencione el elemento.

## Primer entregable para la nueva sesión

Construir primero un recorrido local de principio a fin: seleccionar una unidad, analizar, detener, revisar hallazgos, copiar una ruta y consultar e importar una valoración. Elegir la tecnología teniendo en cuenta el empaquetado portátil para Windows. Antes de probar un disco completo, verificar con una carpeta de prueba que contenga duplicados conocidos, archivos con el mismo nombre pero distinto contenido y referencias de dos proyectos a copias diferentes. Comprobar que detener el análisis libera los archivos y que la herramienta deja intacto su contenido.

## Estado de implementación

En Windows x64, abre el ejecutable portátil `Eliminity.exe` con doble clic. Incluye .NET. Para generarlo desde el código:

```powershell
dotnet publish src/Eliminity/Eliminity.csproj -c Release -p:PublishProfile=PortableWindowsX64
```

Para generar también la CLI en solo lectura con salida JSON (`dist/cli/eliminity-cli.exe`), pensada para integrarse con Toreto (vía llave SSH de comando fijo) o agentes de IA:

```powershell
dotnet publish src/Eliminity.Cli/Eliminity.Cli.csproj -c Release -p:PublishProfile=PortableWindowsX64
```

Comandos principales de `eliminity-cli`:

```powershell
eliminity-cli drives --pretty
eliminity-cli scan C:\Users\Miguel --out analisis.eliminity
eliminity-cli duplicates D:\Modelos --min-mib 100 --out duplicados.eliminity
eliminity-cli inspect duplicados.eliminity --ext .safetensors --duplicates
eliminity-cli compare antes.eliminity despues.eliminity --direct
eliminity-cli assess duplicados.eliminity --file valoraciones.json
eliminity-cli apps --drive C:\
```

El ejecutable visual queda en `dist/portable` y el CLI en `dist/cli`. La solución se organiza en `Eliminity.Core` (motor compartido), `Eliminity` (app WPF), `Eliminity.Cli` (CLI JSON) y `Eliminity.Tests` (pruebas).

Funcionalidades implementadas actualmente:

- **Unidades y equipo**: muestra el nombre del equipo y un selector de unidades internas y USB con etiqueta, capacidad y espacio libre.
- **Análisis local y cancelable**: recorre carpetas o unidades completas con resultados parciales, soporte de rutas largas (`longPathAware`), protección frente a archivos solo en la nube (OneDrive/Files On-Demand sin descargarlos), detección de archivos grandes (≥ 500 MiB) y antiguos (≥ 10 MiB y > 2 años), sin seguir enlaces ni puntos de montaje.
- **Explorador indexado**: navega subcarpetas ordenadas por tamaño, filtra por nombre, extensión, tamaño mínimo y fecha de modificación, y permite lanzar **Buscar duplicados aquí** sin volver a recorrer el disco.
- **Duplicados maestro-detalle bajo demanda**: pre-filtro rápido por cabecera/cola, detección de enlaces físicos (hardlinks) y confirmación por SHA-256, con tabla de grupos ordenable por espacio recuperable estimado y resumen global.
- **Aplicaciones instaladas (solo lectura)**: inventario del registro de Windows con tamaño estimado, ubicación, indicador de si pertenece a la unidad seleccionada, etiqueta **Uso desconocido** y acceso directo a **Aplicaciones instaladas** de Windows.
- **Consultas e importación de valoraciones IA**: incluye equipo y rutas en la consulta, e importa respuestas JSON (objeto o array, con o sin bloques Markdown) tras confirmar la asociación.
- **Lista de revisión, exportación y pestaña Sin revisar**: gestiona estados manuales (`Pendiente`, `Conservar`, `Revisado`) con notas, exporta la lista a Markdown o CSV, abre ubicaciones seleccionando el archivo en Windows, incluye menú contextual y `Ctrl+C`, y permite filtrar hallazgos y omisiones.
- **Informes `.eliminity`, recientes y comparación**: guardado atómico comprimido con metadatos de equipo y volumen, lista de análisis recientes y comparación entre dos análisis con modo acumulativo o **solo cambio directo por carpeta**.

La hoja de ruta de los siguientes cortes está en [docs/roadmap.md](docs/roadmap.md).
