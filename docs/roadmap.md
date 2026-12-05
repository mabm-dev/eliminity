# Hoja de ruta de Eliminity

## Principios

- Funciona localmente y con permisos normales de usuario.
- Nunca borra, mueve, desinstala ni modifica elementos analizados.
- Una acción explícita del usuario es necesaria para guardar, exportar o copiar información.

## Corte 1: análisis local (implementado)

- Selector visual de unidades internas y USB con nombre del equipo, etiqueta, capacidad y espacio libre.
- Recorrido local cancelable con soporte de rutas largas (`longPathAware`), sin seguir enlaces ni puntos de montaje y sin descargar archivos solo en la nube (Files On-Demand).
- Detección de archivos grandes y antiguos con filtros rápidos en **Hallazgos** y **Sin revisar**.
- Duplicados confirmados bajo demanda (desde la barra superior o desde cualquier subcarpeta del **Explorador** sin re-escanear), con pre-filtro rápido, detección de enlaces físicos (hardlinks), SHA-256 y vista maestro-detalle.
- Explorador indexado con filtros por nombre, extensión, tamaño y fecha.
- Copiar rutas (`Ctrl+C`), menú contextual y abrir ubicación seleccionando el archivo en Windows.

## Corte 2: decisión asistida (implementado)

- Consultas por proyecto con nombre del equipo, rutas y metadatos mínimos.
- Importación validada de respuestas JSON (objeto o array, con o sin bloques Markdown) con confirmación previa.
- Evidencia por elemento y proyecto, destacando **Conservar** visualmente cuando hay dependencia confirmada.
- **Lista de revisión** manual con notas, estados, opción de quitar elementos y exportación a Markdown / CSV.

## Corte 3: persistencia, comparación e inventario (implementado)

- Informes `.eliminity` con escritura atómica y metadatos de equipo y volumen.
- Lista de análisis recientes para retomar revisiones.
- Comparación entre dos análisis con cobertura detallada y modo **solo cambio directo por carpeta**.
- Inventario de **Aplicaciones** instaladas en solo lectura con indicador de unidad seleccionada y acceso a Configuración de Windows.
