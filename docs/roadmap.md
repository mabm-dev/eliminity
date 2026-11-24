# Hoja de ruta de Eliminity

## Principios

- Funciona localmente y con permisos normales de usuario.
- Nunca borra, mueve, desinstala ni modifica elementos analizados.
- Una acción explícita del usuario es necesaria para guardar o copiar información.

## Corte 1: análisis local

Implementado en la base inicial:

- Elegir una carpeta o la raíz de una unidad.
- Recorrer archivos sin seguir puntos de unión ni enlaces de directorio.
- Mostrar archivos grandes y antiguos durante el análisis.
- Detener el recorrido y conservar los resultados parciales.
- Registrar omisiones de lectura sin detener el resto del análisis.
- Detectar duplicados confirmados mediante tamaño y SHA-256 bajo demanda.
- Copiar la ruta de un hallazgo.

## Corte 2: decisión asistida

- Seleccionar varios elementos.
- Generar una consulta para un proyecto con rutas y metadatos mínimos.
- Importar y validar una respuesta JSON de una sesión de IA.
- Asociar evidencia a equipo, unidad, ruta y proyecto.
- Destacar **Conservar** cuando una dependencia esté confirmada.

## Corte 3: persistencia explícita

- Guardar y abrir informes en una ubicación elegida por Miguel.
- Mantener las revisiones de proyectos distintas entre sí.
- Incluir metadatos de fecha, omisiones y estado parcial del análisis.

## Verificación antes de analizar una unidad completa

Crear una carpeta de prueba que tenga duplicados reales, archivos homónimos con contenido diferente y dos proyectos que apunten a copias distintas. Verificar que detener el análisis libera los archivos y que la herramienta no modifica nada.
