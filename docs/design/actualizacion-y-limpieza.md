# Actualización, verificación y limpieza

## Update y plan

Update consulta novedades compatibles con intención YAML de la combinación elegida
y guarda plan de versión actual → propuesta por recurso. No descarga pesos ni
mueve archivos. Un pin no se convierte en latest. Error, ambigüedad y ausencia de
evidencia no equivalen a «sin cambios».

Conservar intención, resoluciones de partida, destino exacto y archivos necesarios.
Edición YAML posterior invalida el plan: upgrade pide update nuevo, sin recalcular
otro y aplicarlo silenciosamente. No actualizar otras combinaciones ni descubrir
YAML desconocidos por adivinación.

`update --all` y `upgrade --all` recorren el ámbito global y, en cada proyecto
conocido de la home, todas sus combinaciones registradas. Cada combinación conserva
su propio plan y publicación conjunta; no hay transacción global. Los proyectos
inaccesibles o sin preparar y las combinaciones con archivos ausentes se informan y
se omiten. El fallo de una combinación no detiene las demás y se refleja en el código
de salida. No se admiten otros selectores de ámbito, archivos ni recursos.

`upgrade --auto-clean` limpia sin pedir confirmación, al terminar todos los upgrades,
los ámbitos cuyo upgrade salió bien, con las mismas protecciones que la limpieza.
Un ámbito con alguna combinación fallida o recurso bloqueado por consulta,
ambigüedad o intervención pendiente no se limpia. Un pin fijo o un recurso sin
preparar no impiden limpiar.

`update` consulta además la última release de Coquena, sin esperar el intervalo
diario, y la informa al terminar según las reglas del aviso de versión nueva.

## Upgrade y publicación conjunta

Aplicar el plan persistido sin editar YAML. Sin filtros, conjunto previsto; con
selector, tipo/recurso elegido dentro del plan. Las propuestas válidas forman el
conjunto aplicable. Los recursos bloqueados por consulta fallida, ambigüedad,
preparación ausente o pin fijo se informan y conservan su resolución, sin impedir
aplicar las propuestas válidas. Los recursos sin cambios y los externos se omiten.
Preparar y verificar TODOS los recursos del conjunto aplicable antes de publicar
conjuntamente inventario y resoluciones. Un fallo en ese conjunto conserva la resolución anterior completa,
sin mezcla de shards/versiones ni éxito parcial del conjunto.

Reintentar upgrade conserva las candidatas y operaciones de la misma selección
exacta. Reanudar una descarga de ese conjunto sólo prepara su candidata; upgrade
comprueba el conjunto completo y publica sus resoluciones. Un plan que cambia de
intención o resolución de partida exige update nuevo. No vence por el mero paso
del tiempo ni se sustituye su destino consultando latest durante upgrade.

Se permite preparar con instancia activa, en ubicaciones separadas sin sobrescribir
sus archivos. Instancia conserva snapshot; lock puede representar siguiente ejecución.
Actualizar no reinicia. Preparado no equivale a última buena acreditada.

Reutilizar contenido solo con correspondencia demostrada. Commit, ETag, puntero Git
y digest de pesos no son intercambiables. Reanudar conserva selección exacta.
Externos no se adoptan ni actualizan automáticamente.
Esto incluye copias introducidas por el usuario dentro del proyecto: su ubicación
o un matching informativo con Hugging Face no las convierte en gestionadas.

## Recuperación protegida

Conservar conjunto anterior hasta comprobar nuevo arranque. Tras health check,
nueva última buena reemplaza a anterior; sus recursos solo pasan a limpieza sin
otras protecciones. Éxito local no se importa como éxito desde otra máquina.
Cuando un Up de un proyecto queda sano en un servicio, se retira la última buena
que ese proyecto dejó en otro servicio, en cualquier ámbito, si era su único
consumidor y ninguna receta publica ya en ese servicio. Retirarla no borra
archivos: sus recursos pasan a limpieza sin otras protecciones, y Up informa la
liberación. Una instancia viva de ese servicio sigue protegiendo lo que usa.
Política de [servidores](servidores.md#recuperación-y-fallos).

## Verificación y bloqueos

Verify comprueba la definición de la receta seleccionada y la existencia/integridad
de los recursos que utiliza en su proyecto. `--select` limita la comprobación de
recursos dentro de esa combinación, sin omitir la validación de su definición.
No audita los recursos de su target global. `verify --global` comprueba las
definiciones y recursos del ámbito global; admite `--select` para elegir recursos
de ese ámbito y `--include-unused` para incluir instalaciones no utilizadas del
inventario global. Sólo `--include-unused` requiere el ámbito global.
Los alias de backend y su calificación se resuelven según
[servicios y recetas](servicios-recetas.md#nombres-y-destino).
Primero comprueba la definición y la emisión de argumentos del servicio y los
presets habilitados. Luego audita existencia, tamaño registrado, estructura y
legibilidad de los archivos. Si esa auditoría pasa y se solicitó `--checksum`,
ejecuta la comprobación completa de SHA-256 por archivo
contra la referencia registrada, incluyendo binarios/dependencias gestionados, modelos/shards
y companions. Un fallo de checksum previo permite repetir esta última etapa para
confirmar la recuperación. No equivale a autenticidad del publicador.

No descargar, reparar, rebasar hash, modificar YAML ni resoluciones por verify.
Guardar observaciones locales separadas de referencia. Externo sin baseline no
se certifica. Discrepancia bloquea nuevos inicios que la seleccionen en ambos modos,
sin fallback por integridad ni detener instancia activa.

Nuevo verify exitoso o redescarga completa verificada resuelve el fallo concreto.
Promover descarga a explícita no lo repara. Excluir recurso/preset permite otra
composición sin afirmar que se reparó el archivo. Error YAML se reevalúa al reintentar.

## Origen automático o explícito

Motivo de descarga y propiedad gestionado/externo son independientes.

- Automático: obtenido por YAML/actualización; candidato a limpieza sin referencias.
- Explícito: descarga solicitada por CLI; protegido localmente aunque no esté en YAML.
  La descarga no añade intención ni sube archivos al repositorio.
- Pedir explícitamente uno automático ya presente lo protege sin descargar de nuevo.
- Quitar protección por acción explícita no borra; permite limpieza sin otras referencias.

Edición de intención por CLI no equivale a pedir descarga explícita.

## Limpieza

Proteger instancia activa, identidad incierta, combinaciones registradas, recuperación
vigente, operaciones pendientes y descargas explícitas. No imponer retención de cinco
builds que retire esas referencias. Externos conservan archivos.
Una instancia es activa mientras vive su proceso: si el proceso registrado terminó
o su PID pertenece a otro proceso, la instancia ya no retiene recursos. Si la
identidad del proceso no puede comprobarse, la instancia sigue protegiéndolos.
Una actualización en curso protege sólo lo que descarga, nunca la versión que
reemplaza: eliminar esa versión invalida la actualización. Esa protección dura mientras su plan siga siendo el
registrado para la combinación. Si un `update` posterior reemplazó ese plan, la
actualización ya no puede completarse y deja de retener recursos.
Una copia local registrada como externa también se conserva: pertenecer a la
carpeta no la convierte en archivo propio eliminable por limpieza.

Mostrar recursos elegibles y espacio recuperable, y pedir confirmación antes de borrar.
Medición y plan usan la misma evaluación y selección de ámbitos, tipos y recursos.
Las interfaces cambian la forma de seleccionar, no los algoritmos ni las protecciones.
Una entrada inaccesible del índice de proyectos no es una referencia de uso y no
bloquea recursos de otros proyectos. La limpieza se decide por recurso: propiedad,
protección y referencias registradas que siguen vigentes. La consulta muestra los
recursos sin referencias que pueden eliminarse y los motivos concretos de conservación.
El índice puede depurarse olvidando explícitamente uno o varios proyectos, o todos
los inaccesibles, con vista previa y confirmación. Sólo se retiran sus ubicaciones
del índice; se mantienen los archivos y las referencias independientes.

La preparación de descargas se limpia sólo por selección explícita. Se conservan
ejecutores activos y publicaciones físicas pendientes de incorporación al inventario.
Antes de borrar se comprueban de nuevo el checkpoint, el tamaño y la exclusión del
ejecutor. Se reutiliza la limpieza del motor de descargas; una instalación ya
publicada no se borra al retirar su preparación o registro terminal. Un fallo
conserva evidencia recuperable para reintentar y se informa sin afirmar éxito.
Borrar solo inventario propio; conservar vecinos y archivos añadidos por otros.
Retirar del catálogo las instalaciones eliminadas y las entradas que quedan
sin instalaciones.
Retirada parcial mantiene diagnóstico/estado y es reintentable; no afirmar bytes
liberados hasta que se eliminaron.

Olvidar combinación retira sus referencias/resolución/última buena sin borrar YAML
o pesos. Sin advertencia especial de pérdida de recuperación; sí informar espacio
que queda recuperable y comando para limpiarlo. Referencias independientes y activo
permanecen protegidos. Retirar intención no ejecuta borrado espontáneo.

Verbo prune (alias clean) y confirmación no interactiva se definen en [comandos](comandos.md).
No inferir borrado sin confirmación.

## Referencias entre consumidores y pins

El ámbito global y cada proyecto mantienen inventarios independientes. Un servicio
que publica rutas de otro ámbito mantiene referencias cruzadas a sus revisiones
físicas. Limpieza consulta las raíces disponibles bajo coordinación. Una referencia
registrada cuyo destino no se pudo leer conserva sólo los recursos que menciona;
no bloquea el resto. Una publicación hacia una raíz que ya no existe o un servicio
retirado del registro verificado no está vigente. La contribución de un consumidor
cuya raíz desapareció deja de proteger recursos de un servicio detenido, siempre
que no haya una publicación en curso. Las ejecuciones, recuperación y operaciones
pendientes mantienen sus protecciones independientes. Un error de permisos o
lectura no demuestra que un destino desapareció. Antes del borrado se reevalúan
estas condiciones: una referencia que vuelve a estar vigente invalida la vista previa.
Down confirmado retira la referencia de publicación; otras combinaciones, pins,
última buena y descargas explícitas pueden seguir protegiéndolo. La última buena
se retira cuando el proyecto queda sano en otro servicio.

Update informa novedades de un backend fijado sin cambiar el pin. Upgrade de ese
recurso exige intención latest y plan nuevo; no modifica YAML por sí mismo. El
build antes fijado sigue protegido hasta unprotect explícito, que informa impacto
y no elimina otras protecciones. Cambiar variante tampoco autoriza borrar activos.
