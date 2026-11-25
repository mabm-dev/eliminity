# Eliminity

Eliminity será una aplicación portátil de Windows para revisar qué ocupa espacio en un disco y averiguar qué proyectos dependen de ello. Este documento es el punto de partida del proyecto. La aplicación está pendiente de implementar.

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

El ejecutable queda en `dist/portable`. Para revisar archivos, selecciónalos en **Hallazgos**, **Explorador** o **Duplicados** y pulsa **Marcar revisión…**. Encontrarás sus estados y notas en **Lista de revisión**. **Abrir ubicación** abre la carpeta en Windows y **Guardar análisis…** guarda la lista en el informe.

La primera base está hecha con **C# + WPF (.NET 8)**. Incluye análisis local de una carpeta o unidad, cancelación, hallazgos parciales, omisiones de acceso, copia de rutas y comprobación opcional de duplicados por SHA-256. La hoja de ruta de los siguientes cortes está en [docs/roadmap.md](docs/roadmap.md).
