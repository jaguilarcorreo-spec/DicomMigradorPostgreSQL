# Informe de rendimiento de migraciones

`Informe-Rendimiento.sql` crea en la base de DICOM Migrator unas funciones que devuelven lo mismo que la pestaña **Rendimiento** de una migración, listo para pasar a Excel. Cada función es una hoja. Todas admiten uno o varios lotes a la vez, así que dos lotes salen uno al lado del otro.

Las funciones **solo leen**: no modifican datos ni el esquema de la aplicación. La aplicación no las usa (EF no las conoce) y se pueden borrar sin consecuencias.

## 1. Instalar

Ejecuta el script una vez en la base, con el usuario de la aplicación (`dicom_app_migrator`) o con uno que pueda crear funciones:

```bash
psql -h <servidor> -U dicom_app_migrator -d dicommigrator -f tools/Informe-Rendimiento.sql
```

También se puede abrir y ejecutar entero desde pgAdmin o DBeaver. Repetirlo no da error: vuelve a crear las funciones con la versión del fichero.

## 2. Averiguar los ids de los lotes

```sql
SELECT "Id", "Name", "Status" FROM "Migrations" ORDER BY "Id";
```

## 3. Sacar cada hoja

Sustituye `61, 62` por los ids de tus lotes:

| Hoja del Excel | Consulta | Equivale en la pestaña a |
|---|---|---|
| Resumen | `SELECT * FROM rpt_rendimiento_resumen(ARRAY[61, 62]);` | Tarjetas de arriba (tiempo trabajado, estudios, imágenes, ritmo, hilos, verificación) y capacidad por jornada de 24 h |
| Por tipo | `SELECT * FROM rpt_rendimiento_tipos(ARRAY[61, 62]);` | «Por tipo de estudio» |
| Por jornada | `SELECT * FROM rpt_rendimiento_dias(ARRAY[61, 62]);` | «Ritmo de cada jornada / noche» |
| Por hora | `SELECT * FROM rpt_rendimiento_horas(ARRAY[61, 62]);` | Cada hora de cada jornada: datos para gráficos de ritmo o un mapa de calor |
| Franja horaria | `SELECT * FROM rpt_rendimiento_franjas(ARRAY[61, 62]);` | «Fuerza por franja horaria» |
| Duración | `SELECT * FROM rpt_rendimiento_duraciones(ARRAY[61, 62]);` | «Duración de cada estudio» |
| Incidencias | `SELECT * FROM rpt_rendimiento_incidencias(ARRAY[61, 62]);` | Recuadro «Incidencias» |
| Pausas | `SELECT * FROM rpt_rendimiento_pausas(ARRAY[61, 62]);` | Cada pausa con inicio, fin y tipo (la pestaña no la muestra así) |

Con un solo lote: `ARRAY[61]`.

## 4. Pasarlo a Excel

- **DBeaver:** ejecuta la consulta y, sobre el resultado, *Exportar datos* → *XLSX*. También vale seleccionar la tabla de resultados, copiar y pegar en la hoja.
- **pgAdmin:** ejecuta la consulta y usa el botón de descarga del resultado (CSV), o copia el resultado con cabeceras y pégalo en la hoja.

Los nombres de las columnas ya salen en español, con sus unidades: «Trabajado (h)», «Ritmo (img/s)»…

Si exportas a CSV, Excel en español puede leer mal los decimales con punto. En ese caso, impórtalo con *Datos* → *Desde texto/CSV* e indica el punto como separador decimal. Copiar y pegar desde DBeaver o pgAdmin no tiene ese problema.

## Parámetros opcionales

### Zona horaria

Por defecto, las horas salen en la zona de la primera ventana horaria del lote, como en la pestaña. Si el lote no tiene ventanas, en la zona del servidor PostgreSQL. Para fijarla, pásala como segundo parámetro:

```sql
SELECT * FROM rpt_rendimiento_resumen(ARRAY[61, 62], 'Europe/Madrid');
```

Admiten este parámetro `resumen`, `dias`, `horas`, `franjas` y `pausas`.

### Jornadas nocturnas

Por defecto, cada jornada es un día natural (de 00:00 a 24:00). Si los lotes trabajan con una ventana nocturna, por ejemplo de 22:00 a 06:00, una noche quedaría partida en dos días. Indica la hora a la que empieza la jornada en el tercer parámetro:

```sql
SELECT * FROM rpt_rendimiento_dias (ARRAY[61, 62], NULL, 22);
SELECT * FROM rpt_rendimiento_horas(ARRAY[61, 62], NULL, 22);
```

Así, cada noche es una sola fila con la fecha del día en que empieza. La pestaña lo deduce sola; aquí hay que indicarlo.

## Qué significa cada dato

Las definiciones son las mismas que en la pestaña:

- **Tiempo trabajado:** periodos con algún estudio en curso. Los huecos de menos de 5 minutos cuentan como trabajo. «Trabajado sin auto-pausas» le quita las auto-pausas que caen dentro de esos periodos.
- **Calendario:** del inicio del primer estudio al final del último, con pausas incluidas.
- **Ritmo (img/s):** imágenes migradas / tiempo trabajado. Incluye las auto-pausas cortas: es el ritmo efectivo, el que sirve para planificar con el mismo origen.
- **Hilos trabajando:** suma de lo que duró cada estudio / tiempo trabajado. «Aprovechamiento» es esa media frente a los hilos configurados.
- **Estudios e imágenes por jornada de 24 h:** capacidad estimada con el ritmo de este lote. Para otra duración de jornada, multiplica «Estudios/h» por las horas.
- **Tipo de estudio:** modalidad principal, la primera que no sea SR, PR ni KO.
- **Lote** (hoja *Por tipo*): todos los estudios de la migración, migrados o no.
- **Parte del tiempo:** el tiempo trabajado repartido según lo que tardaron los estudios de cada tipo.
- **Duración de un estudio:** de principio a fin de su C-MOVE. De un estudio reintentado solo se conoce la duración de su último intento.
- **Estudios e imágenes por hora:** cuentan en la hora en que terminó cada estudio.

## Diferencias con la pestaña

- La pestaña agrupa las modalidades minoritarias en «Otras». Aquí sale cada modalidad por separado; se pueden agrupar en Excel.
- La hoja *Resumen* añade la columna **Auditoría incompleta**. Vale `true` si la auditoría antigua del lote se purgó antes de guardar su línea de tiempo: pausas e incidencias pueden salir incompletas, pero tiempos, ritmos y tipos siguen siendo exactos.

## Tiempo de ejecución

Recorren los estudios del lote, igual que la pestaña al abrirse. Con lotes de millones de estudios cada consulta puede tardar de segundos a algún minuto. Conviene lanzarlas fuera de las horas de migración.

## Desinstalar

Al final de `Informe-Rendimiento.sql` hay un bloque `DROP FUNCTION …` comentado. Descoméntalo y ejecútalo para quitar todas las funciones.
