# Novedades de AO 2027

Lo que cambia en cada versión, escrito para el jugador. El juego las muestra en Menú → Novedades.

## 1.2.7 (2026-12-26)

### Casas y correo

- **Comprar una casa** ahora guarda juntos el pago, la llave en la mochila y la venta de la propiedad. Si el servidor se interrumpe antes del próximo guardado, los tres cambios se recuperan juntos.
- Si dos vendedores ofrecen la misma casa, la compra retira la llave de ambos mostradores, incluso si otro jugador tiene abierta la tienda. Los comerciantes ya no aceptan que les vendas de vuelta una llave de propiedad registrada.
- **El buzón** muestra las cartas al hacer doble clic y al volver a abrir la pestaña Correo. Al retirar un adjunto, la bandeja espera la respuesta del servidor y evita los pedidos duplicados.
- Si la mochila y el suelo están llenos, el objeto sigue en la carta. Hacé lugar y volvé a intentar. El botón Borrar se habilita cuando retirás el adjunto.

### Familiares y combate

- La pantalla vuelve a la normalidad al terminar la ceguera, al quitar el efecto o al morir. Recibir otro golpe de ceguera mientras dura el primero ya no deja la pantalla oscura.
- Los golpes y hechizos de los familiares respetan la inmunidad a la parálisis de los jefes, incluido el Rey Dragón.
- Al atacar criaturas, el familiar espera **tres segundos** entre acciones, tanto si lanza un hechizo como si golpea. Si no puede lanzar la magia elegida, puede intentar un golpe en ese turno.
- Una parálisis aplicada después de una inmovilización vuelve a impedir la salida del juego mientras dura.

### Facciones, monturas y navegación

- Los **94 uniformes de facción** que sólo tenían variantes por altura ahora sirven para ambos géneros. También podés usar los que ya recibiste. Se mantienen los requisitos de cada prenda, sus defensas y la facción correspondiente.
- Al embarcar, la montura se desequipa y queda en la mochila. Al desembarcar podés volver a montar. Si una montura había quedado marcada como equipada por error, la marca se corrige al ingresar.
- Los carpinteros reservan una embarcación para navegar y cuentan únicamente las sobrantes al preparar lotes para vender en subastas.
- Después de un reinicio, los bots revisan si tienen un barco utilizable en la bóveda antes de comprar otro. Si el banco no responde, conservan el retiro pendiente.
- Cuando hay varios pasos por agua hacia la misma zona, los bots buscan uno alcanzable. Por ejemplo, entre los mapas 23 y 24 pueden usar la salida vecina si la primera queda fuera de su alcance.

### Controles, mapas y directorio

- El lanzador incluye **Inventario** entre las teclas configurables. Por defecto se abre con B en la interfaz moderna. Si reasignás una tecla, su acción anterior queda libre incluso después de reiniciar.
- El directorio, el menú y el acceso directo usan la dirección raíz del servidor. Si pegás una dirección con una subcarpeta, el cliente te avisa antes de intentar conectarse.
- Se retiraron seis salidas inválidas de las zonas bloqueadas de los mapas 113, 172 y 188. Se conservaron el guardia muerto y las siete placas que apuntaban a gráficos inexistentes, sin asignarles imágenes de otros objetos.

### Espectador y permisos de GM

- Al observar desde un personaje, los sonidos y efectos siguen a la cámara. Ya no se mezclan con los del lugar donde quedó el GM ni se duplican cuando ambos están cerca. Al dejar de observar, vuelve el sonido del personaje.
- La cámara muestra también los diálogos de los bots, los gritos y los globos del chat global. Los sonidos de mapa se oyen donde está el personaje observado.
- Ascender a un jugador a GM desde el panel mantiene su conexión. Recibe los nuevos permisos al volver a ingresar. Si pierde permisos de staff, el servidor cierra la sesión de inmediato.

### Para quienes alojan o distribuyen el juego

- **Actualizá el servidor y el cliente a la 1.2.7** para jugar juntos. No hace falta crear personajes nuevos ni editar el archivo `Server.ini`.
- Las novedades de la versión viajan firmadas en `gamedata/ACTUALIZACIONES.json`. Docker también las muestra con un volumen nuevo. Si personalizaste `data/updates.txt`, tu mensaje conserva la prioridad.
- Los paquetes excluyen la carpeta `data/` completa. El publicador exige los siete archivos de la versión y comprueba sus nombres, estado y huellas SHA-256 antes de marcarla como última versión.
- Se actualizaron las dependencias de armado del escritorio y las instrucciones de compilación, firma y despliegue con Docker. El servidor sigue en .NET 10 LTS.

## 1.2.6 (2026-12-22)

### Bots con barcos propios

- Los carpinteros pueden fabricar su primera embarcación con la madera que reúnen o compran. Reservan un barco que puedan usar y pueden ofrecer los demás en el Centro de Subastas.
- Los bots de otras clases también pueden comprar un barco si les alcanza el oro después de reservar lo necesario para sus provisiones. Comprueban el precio y evitan comprar otro si ya tienen uno o están por retirarlo del banco.
- Se aplican los mismos requisitos que al jugador. La **Barca** pide nivel 25 y 40 de Navegación, la **Galera** pide 55 de Navegación y el **Galeón** pide 75. El requisito de los pasajes entre continentes sigue siendo independiente.
- Al ir de la subasta al banco, los bots pueden abrir hasta tres puertas seguidas. Esto corrige un caso del mapa 1 en el que pagaban la compra y la dejaban en la bóveda.

### Cruces y recuperación de botín

- Si un puente queda cerca, los bots prefieren seguir a pie. Cuando el rodeo es largo o no hay camino por tierra, pueden embarcar, cruzar y desembarcar para continuar el viaje.
- Si se corta el recorrido, buscan una orilla libre. Si otra persona ocupa la salida, vuelven a calcular por dónde salir. También pueden adentrarse en el agua para recoger oro, objetos mágicos útiles y otros materiales de valor cercanos.
- **Al morir en tierra**, el equipo y el oro que caen se reparten únicamente en tierra. Si no queda espacio libre dentro del radio de caída, el personaje conserva lo que no pudo dejar. Se mantiene la regla anterior para las muertes en el agua.

### Para quienes alojan un servidor

- Actualizá el servidor y el cliente a la 1.2.6 para jugar juntos. Los cambios se activan con la actualización del servidor, sin editar el Server.ini ni reiniciar los personajes.

## 1.2.5 (2026-12-21)

### Limpieza del botín y avisos en el chat

- Al empezar cada hora, el servidor retira el botín de criaturas que lleva **al menos 60 minutos** en el suelo. Por ejemplo, un anillo que cayó a las 14:10 sigue ahí a las 15:00 y se retira a las 16:00. Si otra criatura suma objetos al mismo montón, el plazo vuelve a contar desde ese momento.
- Si hay botín por vencer, todos reciben un aviso **5 minutos antes y otro 1 minuto antes**. La limpieza se hace en tandas de hasta 256 montones para repartir el trabajo del servidor.
- Se protegen los objetos que tiran los jugadores, lo que dejan al morir, los montones mezclados y el decorado. El suelo guardado antes de esta versión se conserva porque no se conoce su origen. Las probabilidades de caída siguen iguales.

### Qué levantan los bots

- Los bots comparan los efectos de los anillos con su clase y su equipo. Pueden recoger y equipar un anillo útil aunque el mercader no pague por él. Evitan acumular copias y vuelven a comprobar la cantidad al llegar a la baldosa.
- También pueden juntar materiales de transformación como el colmillo de lobo y ofrecer lotes de hasta tres unidades en subasta si tienen espacio. Los druidas reservan una unidad para sí.

### Carteles más legibles

- Renovamos 71 hojas de gráficos modernos, incluidas siete que solo tenían versión clásica. Los comercios, las casas, los accesos a ciudades y los avisos de Newbie Dungeon tienen letras más claras. También corregimos los nombres de Dorck y Veriil.
- Intermundia ya tiene su propio cartel y el Mesón Hostigado usa un emblema de comida. Retiramos de los dos mapas de Barrios Bajos un aviso invisible que daba indicaciones equivocadas hacia Arghâl.

### Para actualizar el servidor

- Actualizá tanto el servidor como el cliente a la **1.2.5**. Hacé una copia de seguridad antes del primer arranque. SQLite y PostgreSQL incorporan la fecha del botín automáticamente. Con `PersistirSuelo=1` se conserva al reiniciar.
- En `[INIT]` de `Server.ini`, `MinutosBotinNPC` controla la antigüedad mínima. Si falta, se usan 60 minutos. Con `0` se desactivan la limpieza y los avisos. La revisión sigue siendo cada hora en punto, en horario UTC.

## 1.2.4 (2026-12-21)

### Elegí dónde jugar

- En **Jugar → Servidores públicos** podés buscar partida sin pedir una IP. Cada fila muestra el nombre, la dirección, la versión y el tiempo de respuesta. Si el servidor comparte su actividad, también ves cuántos jugadores hay y podés abrir el Top.
- La luz roja indica que el servidor no responde. Conserva su nombre. Si está en línea pero usa otra versión, ves cuál tenés instalada y el botón Entrar queda deshabilitado.
- Usá **Guardar** para agregar un servidor a **Mis servidores**. Ahí también podés seguir entrando por IP o por red local, incluso si el directorio no está disponible.

### Cómo funciona el directorio

- Al abrir la pestaña pública, el cliente descarga la lista de GitHub y consulta directamente los servidores publicados. Cada servidor puede ver tu IP. Tus direcciones guardadas siguen en tu PC.
- **Umbrella Server Argentina** es el primer servidor del directorio. Si administrás otro, podés pedir el alta, cambio o baja desde Issues en Ayrton09/AO-2027. Una vez aprobado el cambio, usá **Actualizar** para ver la lista nueva sin reinstalar la app.
- Para jugar, actualizá el cliente y el servidor a la 1.2.4. Se conservan los personajes y la configuración.

## 1.2.3 (2026-12-21)

### Cómo actualizar

- Esta versión es de mantenimiento. Conservás tus personajes y tu progreso. Las reglas de combate, los drops y el comportamiento de los bots siguen igual.

- **Si jugás en Windows o Linux**, cerrá y volvé a abrir la app para recibir el aviso de actualización firmado. El cliente y el servidor tienen que estar en la misma versión. Si el servidor sigue en la 1.2.2, esperá a que el administrador lo actualice antes de entrar con la 1.2.3.
- **Si alojás una partida**, hacé una copia de seguridad, detené el servidor y actualizalo a la 1.2.3 conservando Server.ini y la carpeta data. No hace falta convertir la base de datos.

### Servidor

- Actualizamos los componentes de registro de eventos e inyección de dependencias de Microsoft de la 10.0.0 a la 10.0.16. Así quedan alineados con el entorno .NET 10 LTS que incluyen los paquetes para Windows y Linux. Si usás el servidor portable, ya viene con todo lo necesario.

### Cliente y herramientas de compilación

- Actualizamos las bibliotecas que usa el empaquetador para descargar, extraer y preparar los archivos de la aplicación. El cliente sigue usando Electron 45.8.2.
- Pasamos de TypeScript 7.0.2 a 7.1.2. Adaptamos los controles de interacciones y mapas propios para que analicen el código con la misma versión que lo compila. Pudimos retirar la segunda copia de TypeScript 5.9.3 que necesitaban esos controles.

## 1.2.2 (2026-12-19)

### Pergaminos del Guerrero

- El Guerrero dejó de vender Espíritu de Leviathan, Temple, Plegaria, Sacrificio Impío y Furor Ígneo. Solo admitían a Guerreros y Mercenarios, dos clases sin maná que no podían aprenderlos.
- Si ya tenés alguno, lo conservás. Al intentar usarlo aparece un aviso, sin consumir el pergamino ni ocupar un espacio en el libro de hechizos. Los mercaderes tampoco aceptan estos cinco pergaminos para revenderlos.
- El libro ahora comprueba que el hechizo exista antes de aprenderlo. Si falta en los datos del servidor, el pergamino queda intacto.

### Criaturas y combate

- El Hechicero de Fuego del Salón Elemental ahora lanza Ráfaga ígnea. Antes intentaba usar un hechizo inexistente y perdía el turno.
- Si una criatura tiene una lista de hechizos incompleta, elige entre los que funcionan. Si ninguno existe y te tiene al lado, puede aprovechar el turno para golpearte. Se mantiene la regla de los mapas sin magia.
- Los guardias vuelven a evaluar sus ataques cuando se recargan los hechizos. Si conviven guardias anteriores y posteriores a una recarga de NPC, cada uno usa los hechizos de su propia ficha.

### Modo espectador para GM

- Si el personaje que observás también está cerca de tu GM, ahora ves sus hechizos, auras, partículas, diálogos y números de daño o curación en la escena que estás mirando. Los efectos en curso se mantienen al renovar la vista.
- Al seguir a alguien a otro mapa, cambiar de objetivo con las flechas o volver a tu personaje, el cliente revisa la memoria usada por los gráficos. Si supera el límite, libera las hojas que quedaron atrás y las vuelve a cargar cuando hacen falta.

### Gráficos y mapas

- Renovamos 31 hojas de suelos modernos, entre ellas caminos, pastos, tierra y piedra. Conservan los bordes y las transparencias para encajar con las baldosas vecinas. Los suelos clásicos siguen disponibles en Opciones → Video → Gráficos.
- La Sierpe y el Demonio ya no desaparecen por instantes al caminar. Quitamos los cuadros vacíos de sus animaciones en gráficos clásicos y modernos.
- Corregimos el recorte de gráficos en Tundra Marabel, Lagunas Solitarias, Cascadas de Nix y otros mapas, y en las animaciones del Jabalí Salvaje y el Rey Dragón. La parte visible conserva su tamaño y posición.
- Si se apaga una fogata y se enciende otra en otro lugar, las llamas aparecen en la baldosa correcta aunque siga habiendo la misma cantidad de objetos en el suelo.
- En Puente Rismont retiramos ocho referencias a un objeto sin ficha ni gráfico. El servidor ya las ignoraba y se conservaron todos los objetos visibles.

### Actualizaciones de seguridad

- La app de Windows y Linux pasa a Electron 45.8.2, con nuevas versiones de Chromium y Node.js. No tenés que instalarlos por separado. También actualizamos la herramienta que comprueba versiones al armar los instaladores.
- Los paquetes del servidor incluyen .NET 10.0.16, que corrige problemas de seguridad en el manejo de conexiones y en la lectura de archivos ZIP y datos JSON. Si alojás una partida, actualizá el paquete completo para recibir estas correcciones.

### Para quienes administran un servidor

- El comando `/reloadnpcs` conserva las probabilidades de botín que se cargaron al iniciar desde `[DROPSNPC]` en `Server.ini`. Antes, las criaturas nuevas podían volver a los valores originales y dar un botín distinto al de las que ya estaban en el mapa.
- Se respetan tanto el 0 % y el 100 % como las probabilidades individuales de un objeto que aparece varias veces en la misma ficha. Si editás el archivo de configuración, reiniciá el servidor para aplicar los valores nuevos.
- Actualizá el servidor y la app a la 1.2.2 para jugar juntos. Quienes ya tienen la app reciben el aviso por el canal habitual de actualizaciones.

### Mantenimiento

- Mejoramos las comprobaciones del archivo de configuración distribuido, de los sonidos de criaturas en Linux y de los 34 colores y estilos del chat. También se verifica que dos altas simultáneas no superen el límite de diez personajes por cuenta.

## 1.2.1 (2026-12-18)

### Bots

- Los bots ya no eligen a los bots de oficio como presa fácil. Contra los jugadores no cambia.
- El bot sin equipo y sin plata caza primero donde no se pelea entre gente.
- Los Mineros ya no se quedan sacando y guardando el piquete de repuesto en el banco.

## 1.2.0 (2026-12-17)

### Gráficos

- Gráficos modernos, redibujados en alta resolución: el suelo, la nieve, los pisos, los árboles, los objetos y los techos del mundo; los personajes con su ropa, cabeza, casco, arma y escudo; las criaturas y los NPC; los íconos de los objetos; los efectos de los hechizos y las partículas.
- Los gráficos modernos vienen activados. Los clásicos se eligen en Opciones → Video → Gráficos.
- Con los gráficos modernos el mundo se dibuja con más resolución, para que se vea el detalle de las hojas nuevas.

## 1.1.26 (2026-12-16)

### Bots

- El bot con la mochila llena guarda en la bóveda lo que no usa para poder comprar comida y bebida.
- El bot con hambre o sed donde nadie le vende usa el pase del pirata aunque tenga plata.
- El bot sin camino seguro hasta la comida se arriesga a cruzar.
- El bot de nivel 15 ya puede pedir el préstamo del banco y hacer el mandado.

## 1.1.25 (2026-12-16)

### App y servidor

- La app de escritorio usa una versión más nueva de Electron, con las correcciones de seguridad del navegador que trae adentro.
- El servidor guarda las partidas con la última versión de SQLite.

### Bots

- Los bots con menos de 100.000 monedas encima guardan en el banco lo que no necesitan para comprar.
- El bot desnudo y sin arma ya no sale a cazar: primero junta para vestirse, y el mandado del banquero se le da aunque tenga energía.
- El bot sin comida, sin runa y sin pirata en una tierra donde nadie le vende vuelve a su hogar pidiéndoselo al sacerdote.

## 1.1.24 (2026-12-11)

### Objetos

- El equipo de facción sólo lo pueden usar los de ese ejército: el de la Armada Real, el de la Milicia o el de la Legión del Caos.
- Al dejar el ejército, o al ser expulsado, se pierde el equipo de facción que se lleva encima. Lo de la bóveda no se toca.
- Los pergaminos de hechizos respetan la clase: hay hechizos que aprende cualquiera y otros que sólo algunas clases.

## 1.1.23 (2026-12-09)

### Bots

- Sólo se mudan a una ciudad de su misma tierra si llegan sin cruzar lo que los mata. De Illiandor a Suramei, los de poca vida ya no se meten en el Sendero de los Ents.
- La mudanza que se corta a mitad de camino se retoma enseguida.
- Sin nada que cazar en su tierra, o desnudos y sin quien les venda ropa, y sin plata para el pase, el pirata los cruza gratis a otra tierra, a Rinkel si se puede. Sólo a los bots.
- Varados en el mar abierto ya no intentan usar la runa, que ahí no anda.
- Con la plata apartada para la comida ya no se van lejos a juntar fruta.

## 1.1.22 (2026-12-07)

### Bots

- Se mudan de hogar adonde les toca el doble de caza, aunque allá haya más bots. Los de Tiama, una isla con poca caza, se van a Rinkel. Y la mudanza a la ciudad con menos bots ya no los lleva adonde les toca menos caza.
- El que se muda lejos camina hasta el hogar nuevo aunque quede a diez mapas, como de Illiandor a Suramei, y con la mochila llena tira lo que menos vale para poder comprar el pase.
- El que no tiene para comer no vuelve al mostrador con la misma plata que no le alcanzó, caza aunque el lugar ya tenga su cupo de bots, y si no encuentra dónde, caza como el que está arruinado.
- Sin plata para comer vende lo que algún mercader cercano le compra, la montura y las Pociones Rojas justas para comer. Desnudo, las justas para la ropa, y se viste antes de comprar pociones o guardar para la herramienta.
- Con el hambre y la sed en cero va primero por la comida.
- Al bot sin nada y sin comida el banquero le vuelve a prestar aunque deba, como mucho una vez cada media hora. A los jugadores no les cambia nada.
- No cruza a una tierra donde no lo atiende nadie. Si igual queda varado ahí, primero usa la runa, y sin runa el pirata lo cruza gratis. Sólo a los bots.
- Encerrado en una esquina de salidas o en un edificio con la puerta cerrada, sale solo.

## 1.1.21 (2026-12-06)

### Editor de mapas

- Nueva capa Agua: marca en azul lo que el juego toma como agua, donde no se camina y se navega en barco. El juego lo decide por el piso: un piso de agua sin nada encima en la capa 2.
- En la paleta, los pisos de agua llevan una raya azul, y al elegir un piso el editor dice si lo que se va a pintar es agua, tierra o parte y parte.
- El agua elegida en la paleta se pinta como el agua del juego, animada. Antes se pintaban sus cuadros sueltos, que el juego toma como tierra caminable.
- Al revisar o exportar un mapa del juego, avisa cuántas baldosas que eran agua quedaron como tierra, y al revés.

## 1.1.20 (2026-12-06)

### Bots

- Se mudan de hogar cuando su ciudad tiene demasiados bots, también desde una isla como Tiama. Antes casi nunca les convenía irse.
- Para cruzar a otra tierra compran el pase que los deja en la ciudad adonde van, nunca uno que los deje entre guardias que los atacan. El de Tiama a la tierra de Rinkel los dejaba en Ullathorpe.
- El que pelea con arma y se quedó sin ninguna se compra la más barata, aunque tenga que usar la plata que guardaba para ropa o para pociones. Antes un Ladrón sin arma se quedaba en Tiama casi sin poder lastimar a los lobos.
- Si ni así le alcanza para el arma, le vende al Alquimista las Pociones Rojas justas para pagarla.

## 1.1.19 (2026-12-05)

### Juego

- El que tiene el hogar en una ciudad cuyos guardias lo atacan, como el renegado que lo eligió en Ullathorpe siendo ciudadano, vuelve con la runa, o de muerto con el /HOGAR, a una ciudad neutral de su misma tierra, o a Rinkel si no hay ninguna, con un aviso. Desde Ullathorpe o Illiandor es Rinkel. Antes revivía entre los guardias que lo mataban.

### Servidores

- Nueva opción `VolverALaNeutral` en el `Server.ini` para lo de arriba. Viene en 1; con 0 la vuelta es al hogar, como en el original.

### Bots

- Los que pelean con magia caminan entre un hechizo y el siguiente: el Mago se aleja mientras vuelve el hechizo, el que persigue se arrima y el Clérigo, el Paladín y el Asesino se ponen al lado del que dejaron quieto. Antes se quedaban parados después de cada hechizo.
- El renegado con el hogar entre guardias que lo atacan no pide que lo revivan ahí: vuelve a revivir a la ciudad neutral y se cambia el hogar.
- En el mapa donde los deja la runa no la usan para salir de un encierro: caían en el mismo lugar y la volvían a usar sin parar.
- El que se quedó sin plata ni pociones y no tiene nada flojo cerca, como en la isla de Tiama, caza igual lo que cazaría con pociones: antes se quedaba parado en la ciudad sin poder salir de ahí.

## 1.1.18 (2026-12-05)

### Bots

- Ya no levantan del piso lo que no vale nada y no les sirve, como los anillos que el mercader paga a cero: pasan menos tiempo agachados en los mapas peligrosos.
- El bot que muere no vuelve enseguida a cazar al mapa inseguro donde lo mataron: lo deja diez minutos, o media hora si ya murió dos veces ahí.
- Para ir a comprar las pociones de fuerza y agilidad cruzan los mapas con peligro como cuando van por hechizos, y el Alquimista cuenta como destino.
- El Cazador con pocas flechas pasa por el Centro de Subastas más seguido a buscarlas.

## 1.1.17 (2026-12-04)

### Servidores

- Nueva opción `EditorDeMapas` en el `Server.ini`: con 0 el servidor no le da a nadie los datos de sus mapas que usa el editor: qué objeto hay en cada baldosa, los triggers y dónde nace cada criatura. Lo que el juego dibuja se sigue viendo igual. Viene en 1, como hasta ahora.

## 1.1.16 (2026-12-04)

### Chat

- Lo importante de cada mensaje se resalta en color sobre el texto blanco: el hechizo que usás, a quién atacás o matás, el daño, las curas, la experiencia, el oro y lo que deja caer una criatura.

### Bots

- Dos bots que se cruzan de frente se esquivan cada uno por su derecha, en vez de correrse para el mismo lado y seguir chocándose.

## 1.1.15 (2026-12-03)

### Gráficos

- El mundo se ve suavizado otra vez, y la luz de faroles, fogatas y portales vuelve a degradarse en vez de verse en cuadrados.
- Ya no llueve adentro de los dos Newbie Dungeon.

## 1.1.14 (2026-12-03)

### Ranking

- La tabla de posiciones se puede ordenar por nivel, por usuarios matados (Kills) o por criaturas matadas (Farm), y filtrar por clase y por raza: por ejemplo, los magos de más nivel o los elfos con más kills.
- El juego tiene un botón Ranking en el Menú que la muestra sin salir del juego.

### Mundo

- Ullathorpe, Nix, Nueva Esperanza, Illiandor y Tiama tienen a sus Hechiceros en una casa nueva, y Lindos suma los suyos.
- Retoques en Tiama, sus alrededores, la tundra y el océano abierto.

## 1.1.13 (2026-12-02)

### Editor de mapas

- Cada servidor puede usar sus propios mapas: el dueño pone en la carpeta `mapas/` los archivos que exporta el editor y reinicia. El servidor los revisa al arrancar, avisa por qué no usa el que tenga un problema, y los jugadores los ven al entrar sin actualizar nada.
- Al exportar, el editor avisa sólo de los problemas que se agregaron, no de los que el mapa ya traía.

## 1.1.12 (2026-12-02)

### Servidor

- Cada servidor puede elegir en su Server.ini qué jefes salen de errantes y en qué mapas pueden caer, en qué mapas aparecen los tesoros, qué objetos traen y cuánto se ve el cofre abierto. Al arrancar, el servidor dice cuántos lugares y jefes quedaron posibles.

### Proyecto

- Las herramientas que arman la app de escritorio usan versiones con los arreglos de seguridad publicados. La app que se descarga no cambia.

## 1.1.11 (2026-12-02)

### Servidor

- Tesoros escondidos: cada dos horas aparece un cofre en algún mapa de campo y el servidor avisa en cuál. El primero que lo abre se lleva oro y, a veces, un accesorio raro. Si nadie lo encuentra en una hora, se pierde.
- Jefes errantes: cada tres horas uno de los jefes del juego aparece en una zona peligrosa, con aviso a todos. Si nadie lo derrota en media hora, se va.

### Editor de mapas

- La app tiene un editor de mapas en el menú principal. Se elige un servidor y se abren sus mapas para pintar el suelo, las capas y los techos; marcar bloqueos, zonas y salidas; y poner objetos y criaturas. También se pueden crear mapas nuevos y copiar pedazos de un mapa a otro.
- El editor revisa el mapa antes de guardarlo y guarda un borrador mientras se trabaja. El archivo que exporta se le manda al dueño del servidor para sumarlo al juego.

## 1.1.10 (2026-11-30)

Los bots gastan mucho menos: un servidor puede tener mil sin que el juego se trabe. Y los gráficos vuelven a las hojas del original.

### Servidor

- Los bots eligen el camino sin recorrer el mapa entero en cada paso, y el servidor busca a los jugadores cercanos sin revisar a todos los conectados. Con 1000 bots adentro, el servidor pasó de usar unos once núcleos del procesador y trabarse a cada rato a usar menos de uno, con cada vuelta del juego en menos de 3 milisegundos. Los bots juegan igual que antes.
- A los bots ya no se les mandan los sonidos y efectos que no usan.

### Cliente

- El mundo, los personajes y los objetos se dibujan con las hojas del original, sin el agrandado de antes, que no se notaba en pantalla. El arte ocupa dieciséis veces menos memoria en el cliente, la descarga es más chica y cambiar de mapa traba menos. Los jinetes mirando al oeste ya no tienen la cabeza flotando sobre los hombros. El mundo se ve con el píxel nítido del original, sin el borroneado que le quedaba al agrandarlo en pantalla.

### Proyecto

- El repositorio tiene una política de seguridad: las vulnerabilidades se reportan en privado desde la pestaña Security de GitHub.

## 1.1.9 (2026-11-29)

Los bots nuevos llegan más rápido, y Ullathorpe también vende los hechizos para todas las clases.

### Servidor

- En un mundo nuevo todos los bots están adentro en menos de una hora: siguen entrando por tandas cada 5 minutos, pero con muchos bots la tanda es más grande. Con 1000 entran de a 84; antes, de a 6, la última tanda llegaba unas 14 horas después del arranque.

### Mundo

- Ullathorpe tiene los dos Hechiceros que venden los hechizos para todas las clases, en el templo al lado del sacerdote, como las demás ciudades donde se puede tener el hogar.

### Cómo actualizar

- Actualizá el servidor a **1.1.9**. Conservá tu `Server.ini` y la carpeta `data`.

## 1.1.8 (2026-11-29)

Los servidores pueden tener hasta mil bots.

### Servidor

- `Bots` en `Server.ini` acepta hasta **1000** (antes 256), y el catálogo suma nombres hasta 1311. En un mundo nuevo los bots nuevos siguen entrando de a 6 cada 5 minutos, así que con 1000 la última tanda entra unas 14 horas después del arranque.

### Cómo actualizar

- Actualizá el servidor a **1.1.8** y subí `Bots` en tu `Server.ini`. Conservá tu `Server.ini` y la carpeta `data`. El cliente de escritorio no cambia, pero podés actualizarlo igual.

## 1.1.7 (2026-11-29)

Esta versión pone al día lo que usan por dentro la app de escritorio, el cliente y el servidor. No cambia nada del juego.

### App y servidor

- La app de escritorio usa una versión más nueva de Electron, con las correcciones de seguridad del navegador que trae adentro.
- El cliente se arma con la versión nueva de TypeScript y el servidor usa la última corrección del conector de PostgreSQL.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.7**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.6 (2026-11-29)

Esta versión saca a los bots del pozo: el que se queda sin plata vende lo que tiene guardado, usa las pociones de la bóveda, toma agua del río con la botella y junta fruta del bosque. Los que usan magia salen a comprar hechizos, y casi todas las ciudades venden los hechizos para todas las clases.

### Bots

- El bot que se queda sin plata y sin comida ni bebida va al banquero, saca de la bóveda lo que más vale y lo vende para comprar. Antes se quedaba quieto al lado del banco, con la energía en cero y la bóveda llena de escudos y armas: en el servidor de prueba eran casi la mitad de los bots.
- Los bots de Rinkel compran la comida y la bebida en el Puerto aunque tengan la plata en el banco. Antes iban y venían por el Puerto sin comprar nada, con la energía en cero.
- Los bots usan las pociones que guardaron en la bóveda antes de comprar más: si van por pociones y tienen guardadas, pasan por el banquero y las sacan. Antes las volvían a comprar; en el servidor de prueba tenían más de ochenta mil rojas guardadas.
- Los bots compran una botella vacía cuando les sobra la plata, la llenan en el río y toman de ella cuando no tienen otra bebida. Sin plata, juntan la fruta del bosque si la tienen a mano sin pasar por lugares peligrosos.
- Los bots que usan magia van a comprar hechizos aunque el camino a la ciudad tenga criaturas peligrosas, si llevan las pociones para pelear. Antes no salían de donde cazaban: en las pruebas, una Maga de nivel 26 con 400 mil monedas sabía un solo hechizo, y ahora aprende Paralizar, Remover parálisis y los de ataque.

### Mundo

- Todas las ciudades donde se puede tener el hogar, salvo Ullathorpe, tienen los dos Hechiceros que venden los hechizos para todas las clases: los de ataque, parálisis y maldiciones, y los de cura, invisibilidad y llamados. Los hechizos de cada clase se siguen vendiendo en Rinkel, Banderbill y Suramei; por eso Nueva Esperanza y Tiama ya no tienen al Druida y al Clérigo de la 1.1.4.
- La fruta de los bosques (manzanas, sandías y bananas) se junta y queda en el piso: a los diez minutos se puede volver a juntar. Antes desaparecía hasta que se reiniciaba el servidor.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.6**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.5 (2026-11-28)

Esta versión cambia cuándo salen a pelear los bots: ya no buscan pelea en la puerta de un pueblo, cargados, ni contra uno mucho más débil. Mueren menos y los más chicos pueden progresar.

### Bots

- Los bots ya no salen a buscar pelea en la puerta de un pueblo, por donde pasan todos al entrar y salir, ni cuando van cargados con lo que juntaron. Antes casi cuatro de cada diez muertes entre bots eran al lado de la entrada a Rinkel.
- Los bots ya no salen a cazar a uno que tiene siete niveles menos o más. Si el más débil le pega, se defiende igual. Así los más chicos pueden progresar sin que los fuertes les saquen todo.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.5**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.4 (2026-11-28)

Esta versión reparte a los bots: ya no se amontonan en los mismos lugares de caza ni en la misma ciudad, y los más débiles tienen dónde progresar. Además, Nueva Esperanza y Tiama tienen magos que venden hechizos de clase.

### Bots

- Los bots se reparten entre los lugares de caza. En cada mapa cazan los que caben según las criaturas que nacen ahí; si ya está lleno de bots, el que llega busca otro, y si sobran, se quedan los de más nivel y los demás se van. Antes se amontonaban en los mismos lugares, los más fuertes se quedaban con todo y los más débiles no progresaban.
- El bot cuyo hogar está lleno de bots se muda a la ciudad con menos, de su bando o neutral, donde le vendan y desde donde tenga para cazar lo mismo que donde está. Si queda en otra tierra, cruza en pasaje.

### Mundo

- El Druida de Nueva Esperanza y el Clérigo de Tiama venden los hechizos de su clase, como los de Rinkel, Banderbill y Suramei.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.4**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.3 (2026-11-27)

Esta versión arregla lo que hacían los bots con su equipo y con el banco: se ponen lo que compran, recuperan lo que guardaron cuando se quedan sin nada, no salen a cazar con la mochila llena, y ya no quedan varados en lugares donde nadie les vende.

### Bots

- Los bots se ponen el equipo que compran. Antes lo guardaban en el banco antes de ponérselo y en el viaje siguiente lo volvían a comprar. Ahora en el banco guardan sólo lo repetido y lo que es peor que lo que usan.
- El bot que se queda sin nada después de morir saca de la bóveda lo mejor que tiene guardado para ponerse, antes de comprar o pedir prestado.
- Con la mochila llena, el bot va al pueblo a vender y a guardar en el banco aunque tenga mucha plata. Antes el rico salía a cazar con las 25 ranuras ocupadas.
- El bot que muere sin la runa en un lugar desde el que no llega a ningún pueblo que le venda (por ejemplo, un ciudadano o un renegado en las Ruinas del Destino) vuelve a su hogar en vez de revivir ahí. Antes revivía con el sacerdote de ese lugar y se quedaba quieto, desnudo, sin poder comprar.
- Los bots entran a cada mapa por el lado desde el que se llega caminando adonde van. Antes, a veces entraban por una franja del borde separada por una pared y se volvían: así el Pescador que perdía la caña no llegaba nunca al que la vende en el Puerto de Rinkel.
- El Cazador ya no compra armas de mano. Mejora el arco (el Compuesto, el Reforzado y los que hace el Carpintero) en las tiendas y en la subasta, y se pone siempre el mejor arco y las mejores flechas que tiene.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.3**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.2 (2026-11-27)

Esta versión hace que los bots peleen más con la gente, cada uno con su carácter, y que los de oficio trabajen de verdad: juntan, fabrican y venden en la subasta lo que hacen, y se compran entre ellos los materiales.

### Bots en la pelea

- Los bots se animan más a pelear con gente. Cada uno tiene su carácter: unos son agresivos y pelean con quien les saca hasta 10 niveles, otros normales (hasta 7) y otros prudentes (hasta 4), y se animan con 3 niveles más si tienen un aliado cerca. También aguantan más antes de dejar una pelea: el agresivo se va con un cuarto de la vida.
- El Mago inmoviliza a la persona con la que pelea de entrada, antes de alejarse.
- Los bots persiguen a la persona con la que pelean hasta alcanzarla o hasta que se mete en una zona segura.
- Para escaparse de una criatura que no pueden matar, primero la inmovilizan si pueden, o se ponen invisibles o se ocultan, y después se alejan.
- Las clases que pelean con magia (Mago, Clérigo, Bardo, Druida, Paladín, Asesino y Nigromante) también compran la poción Amarilla y se la toman antes de pelear con otra persona, para esquivar más golpes.

### Bots de oficio

- Los bots de oficio (Leñador, Carpintero, Pescador, Minero, Herrero y Sastre) a veces dedican la sesión entera a su trabajo, en vez de salir a cazar entre tanda y tanda. El Druida también, de vez en cuando.
- **Leñador:** vende la leña en la subasta, en lotes de 500, en vez de vendérsela barata al mercader.
- **Carpintero:** le compra la leña al Leñador y fabrica lotes de 500 flechas, rotando entre todos los tipos que sabe hacer. Cada tanto hace un arco y, de vez en cuando, una Barca o una Galera. El que ya tiene plata no tala en mapas inseguros: fabrica en zona segura y, antes de salir a cazar, guarda en el banco la leña y lo que tiene a medio hacer y pone a la venta lo terminado.
- **Herrero:** fabrica como en el original: compra el Martillo de Herrero, va a la tienda de armas, se pone al lado del yunque con el martillo en la mano y ahí fabrica con los lingotes que le compra al Minero. Hace su mercado en un pueblo que tenga yunque, y si no tiene plata para los lingotes sale a cazar hasta juntarla.
- **Minero y Pescador:** compran de novato un segundo Piquete o una segunda Caña y lo guardan en el banco. Si pierden el suyo al morir retiran el de repuesto, porque pasado el nivel 15 ya no llegan a las tiendas que los venden.
- **Pescador:** cuando junta mucho pescado va a vendérselo al vendedor de comida, aunque tenga plata de sobra.
- **Pieles y Sastre:** los bots ya no guardan en el banco las pieles de lobo y de oso. Las juntan y las publican en la subasta en lotes de 100, y el Sastre se las compra. Lo que pasa de 300 se lo venden al Vendedor General. El Sastre le vende las Vestimentas comunes al Vendedor General, y cuando ya sabe hacer túnicas y gorros los pone en la subasta.
- **Druida:** se fabrica sus propias Pociones Rojas y Azules cuando le faltan y ya sabe la receta.
- Lo que fabrican tiene el precio sacado de los materiales que lleva, más la mitad. Por ejemplo, 500 Flechas salen 4.875 con compra directa, y una Galera 195.000.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.2**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.1 (2026-11-25)

Esta versión arregla el modo espectador, que no mostraba casi nada de lo que pasaba alrededor del observado, y hace que los bots compren como un jugador y cuiden lo que llevan encima.

### Modo espectador

- El que observa ahora ve y escucha lo que pasa alrededor del jugador o bot que mira: los golpes, los hechizos, las pociones que toma, el daño sobre la cabeza y lo que dicen.
- Se ven los portales y las partículas del mapa observado, como las fogatas y las fuentes.
- Cuando alguien muere al lado del observado, se ve su fantasma desvaneciéndose.

### Bots

- Los bots ya no compran desde afuera de las casas. Si el mercader o el banquero atiende adentro, el bot entra, y si la puerta está cerrada la abre. Antes le compraba parado del otro lado de la pared.
- Pasado el nivel 15, cuando el bot termina sus compras en un pueblo con banquero, guarda en la bóveda lo que no usa y perdería al morir: las armas, armaduras, cascos, escudos, anillos y pieles que no lleva puestos. De las pociones guarda la mitad de las rojas si tiene más de 1.000, y la mitad de las azules si tiene más de 2.000.
- En la mochila se queda lo que piensa vender en la subasta, las herramientas de su oficio, las pieles del Sastre y el arco del Cazador.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.1**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.1.0 (2026-11-23)

Esta versión trae un préstamo del banco para el que se quedó sin nada, una lista de subastas que se actualiza sola y, sobre todo, bots que juegan cada uno a la manera de su clase.

### Préstamo del banco

- Si pasaste el nivel 15 y te quedaste sin nada (menos de 100 monedas sumando lo que llevás encima y lo que tenés en la bóveda), hacele doble clic al banquero y te presta 300 monedas. Alcanzan para 50 de comida, 50 de bebida, una ropa y un arma: lo justo para volver a salir a cazar.
- Mientras debas, no te presta otra vez. El préstamo se devuelve depositando: lo próximo que dejes en el banco paga primero la deuda.
- Si hosteás un servidor, el monto se cambia con `PrestamoDelBanco` en el `Server.ini`. Con 0 no hay préstamo.

### Subastas

- Con la ventana del Centro de Subastas abierta, la lista se actualiza sola cada vez que alguien publica, oferta, compra o cancela, y cuando vence una subasta. Ya no hace falta apretar Actualizar para ver lo nuevo.
- Se sigue actualizando mientras estés al lado del Subastador, hasta 10 minutos después de abrirla o de apretar Actualizar.

### La runa y el hogar en el Dungeon Newbie

- Al subir a 16 adentro del Dungeon Newbie el juego te cambia el hogar. Pero si subías afuera, tu hogar seguía siendo el dungeon, y como ahí sólo entran los novatos, la runa no te llevaba a ningún lado.
- Ahora la runa te muda igual que si hubieras subido adentro: el ciudadano a Nix, el republicano a Illiandor y los demás a Rinkel, y te lleva a tu hogar nuevo.

### Los bots juegan según su clase

- **Elegir la pelea:** cada clase mira el nivel y la clase del otro antes de atacar. Si la pelea no le conviene no la busca, y si el otro lo persigue lo inmoviliza y se va del mapa.
- **Mago:** pelea de lejos con hechizos y se aleja de las personas y criaturas que lo lastiman.
- **Clérigo:** se arrima al rival y le pega con el arma.
- **Asesino y Paladín:** inmovilizan al rival y después le pegan.
- **Bardo, Druida y Nigromante:** también eligen con quién pelear según el nivel y la clase del otro.
- **Guerrero, Gladiador, Cazador y Mercenario:** compran la poción Verde y la Amarilla en el Alquimista y se las toman antes de pelear con otra persona. Para hacerles lugar, venden lo que su clase no usa.
- **Ladrón:** se hace Renegado y roba, aunque tenga un rival a la vista.
- **Cazador:** compra arco y flechas. Si el arco es de dos manos se saca el escudo, y cuando le quedan pocas flechas pasa por la subasta a buscar más.
- **Carpintero:** fabrica flechas y las publica en la subasta.
- **Minero:** compra el piquete de novato y, desde el nivel 12, el Carro de Minería. Va a las minas acompañado por otro bot aliado, que lo espera, lo sigue hasta adentro de la mina y se queda con él mientras mina.
- Los bots nuevos nacen con la raza que más le conviene a su clase.

### Otras mejoras de los bots

- Los que tienen montura andan montados al aire libre. Se bajan sólo bajo techo y en los dungeons, y al salir se vuelven a subir. Antes decían que se subían y seguían a pie.
- El que se queda sin plata va al banquero a pedir el préstamo. Si está encerrado por una puerta la abre, y si no tiene un banquero cerca vuelve a su casa con la runa.
- El que no tiene ropa ni arma ya no va a comprar a un pueblo cuyos guardias lo atacan.
- El que queda varado lejos de todo pueblo que le venda busca la salida. Si la única es por un mapa con guardias que lo atacan, se arriesga a cruzarlo.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.1.0**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.0.42 (2026-11-20)

### Visor de mapas: el mundo entero

- El botón **Mundo** arma toda la superficie con la grilla del mapa del juego, cada mapa con los colores del minimapa. Elegí el zoom (todo el mundo, x1, x2, x4 o x8) y arrastrá para moverte. Pasá el mouse para ver qué mapa es y hacé clic para abrirlo en detalle.
- Las **cuevas y subsuelos** no tienen lugar en la grilla y van en una lista aparte, con buscador por nombre o número y el mapa desde el que se entra a cada uno.
- **Abrir carpeta** carga todos los `.csm` de una carpeta de una vez. El mundo se arma con tus mapas encima de los del juego y los tuyos quedan con marco naranja. En la lista de cuevas, los tuyos dicen "(tuyo)".
- Al abrir uno de tus mapas desde el mundo o la lista, se compara solo con el del juego, igual que antes.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.0.42**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.0.41 (2026-11-20)

### Visor de mapas

- El servidor ofrece la página `visor-mapas.html`, por ejemplo `https://tu-servidor/visor-mapas.html`. Arrastrá uno o varios archivos `.csm` y los ves dibujados con los gráficos del juego, sin entrar con un personaje.
- Si el archivo se llama como el mapa del juego (por ejemplo `mapa12.csm`), se compara solo con el mapa 12 y las baldosas distintas quedan marcadas en naranja. El panel cuenta cuántas cambian y en qué capa: suelo, objetos, decorado, techos, objetos colocados, bloqueos, salidas o criaturas.
- Pasá el mouse por una baldosa para ver qué tiene tu archivo y qué tiene el juego. Podés alternar entre tu archivo, el mapa del juego y las diferencias, mostrar u ocultar capas y cambiar el zoom.
- También sirve para ver cualquier mapa del juego: escribí su número y tocá Ver.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.0.41**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.0.40 (2026-11-20)

### Modo espectador

- Quien hostea elige qué rangos de staff pueden usar el modo espectador con `ModoEspectador` en el `Server.ini`. Por ejemplo, `ModoEspectador=Admin,Dios` lo deja para Admins y Dioses, y `ModoEspectador=Nadie` lo apaga. Sin la clave pueden todos los rangos, como hasta ahora.
- Si tu rango no está habilitado, el servidor te avisa al intentar observar. Al recargar el `Server.ini`, se cierran las vistas de los rangos que se quitaron.
- Mientras observás, el chat te avisa que sólo acepta `/espectar` y `/dejardever`, en lugar de descartar el mensaje sin decir nada.

### Lista de servidores

- Al entrar a un servidor que no responde, los demás de la lista conservan su estado. Antes podían quedar en "buscando…" hasta la consulta siguiente.

### Bots

- El bot que hace el mandado del banquero sólo va al sastre si el mapa donde está tiene ese mandado.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.0.40**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`. El actualizador agrega `ModoEspectador` con los cinco rangos.

## 1.0.39 (2026-11-20)

### Botín de criaturas

- Cada criatura usa las probabilidades de su ficha de CoverAO 2021. El anillo de Carisma del lobo cae al **0,8 %**, el colmillo al **1,5 %** y el Pendiente del Arquero de la Tortuga Gigante al **0,3 %**. Antes los tres caían al 50 %.
- La Tortuga Gigante deja su escudo y el Oso Pardo deja su piel al **100 %**, si hay lugar en el suelo.

### Configuración del servidor

- La sección `[DROPSNPC]` del `Server.ini.ejemplo` lista las **160 tiradas** agrupadas por criatura. Podés ajustar cada porcentaje, desactivar una caída con `0` o garantizarla con `100`. Los cambios se aplican al reiniciar.
- Al cambiar rangos desde el panel o editar un ajuste con `/SETINIVAR`, el servidor conserva los comentarios y la tabla de botín. El actualizador conserva los valores personalizados y los nombres con tildes en archivos UTF-8 y Windows-1252.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.0.39**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.0.38 (2026-11-19)

### Apariencia de los personajes

- La cabeza del orco podía quedar despegada del cuerpo al mirarlo de perfil. El cliente ajusta el encaje según el cuerpo, la cabeza y la orientación. El casco acompaña el ajuste y los pasos de la animación conservan la misma altura.
- La corrección se aplica a las seis razas, tanto con el cuerpo base como con armadura. También sirve para las combinaciones que dejaban una separación entre la cabeza y la ropa.

### Panel del modo espectador

- Al observar, el panel muestra el nombre, nivel, experiencia, vida, maná, energía, hambre, sed, atributos, oro, inventario y conjuros del personaje seguido. Los datos se actualizan aunque se quede quieto.
- El panel es de solo lectura y sigue al objetivo cuando usás las flechas. Funciona en las interfaces clásica y moderna, también al entrar como espectador desde la selección de personajes. Si observás desde tu GM, al salir recuperás su panel.

### Ruta al banco de Rinkel

- Cuando un bot sale del Puerto de Rinkel (mapa 99) para hacer el mandado de ropa, busca una entrada al mapa 20 desde la que pueda llegar al banquero. Antes podía cruzar por una salida vecina que lo dejaba del lado aislado de la muralla.
- El viaje al mandado conserva la entrada que da acceso al banco. El encargo y el pago de 150 monedas se hacen en el juego, con el banquero y el sastre.

### Cómo actualizar

- Actualizá el cliente de escritorio y el servidor a **1.0.38**. Si hosteás, conservá tu `Server.ini` y la carpeta `data`.

## 1.0.37 (2026-11-19)

### Recuperación de personajes varados

- Si un bot perdió la ropa y la plata que lleva no alcanza, consulta su saldo en la bóveda. Con los ahorros disponibles vuelve a buscar ropa antes de gastar en pociones.
- Si ya dejaste de ser novato y te quedaste sin ropa, casi sin energía y con menos de 60 monedas entre el bolsillo y la bóveda, hacé doble clic en el banquero de un pueblo seguro con sastre. Entregá el encargo al sastre de ese mismo mapa para cobrar **150 monedas** y abrir la tienda. Cada personaje puede cobrar un mandado cada 30 minutos.
- Los bots también hacen el mandado. Usan la paga para vestirse y, si llegaron con hambre o sed, reponen comida y bebida antes de las pociones. En la prueba de Avanzada republicana, los tres que estaban varados volvieron a equiparse, recuperaron energía y salieron a cazar.

### Cupo de bots para hosts

- Podés configurar hasta **256 bots** con `Bots` en `Server.ini`. El catálogo suma 200 nombres y conserva el orden de los nombres anteriores. Los bots usan conexiones internas y `MaxUsers` limita las conexiones de red.
- Los personajes nuevos entran de a seis cada cinco minutos. Los que ya tienen ficha vuelven de a uno cada 1,5 segundos para repartir la carga inicial.

### Cómo actualizar

- Si jugás desde la app de escritorio, aceptá el aviso de actualización a **1.0.37** o bajá el instalador de esta release.
- Si hosteás, actualizá también el **servidor a 1.0.37** y conservá tu `Server.ini` y tu carpeta `data`. El servidor aplica la migración de la base al iniciar. El cliente y el servidor tienen que usar la misma versión.

## 1.0.36 (2026-11-19)

### Rendimiento del servidor

- El servidor procesa las reapariciones cuando vence su espera, sin recorrer todos los puntos de aparición en cada vuelta. Cuando varias criaturas deben volver juntas, se conserva su orden de aparición.
- Cuando una criatura se mueve, el servidor prepara una sola vez cada aviso de movimiento, aparición o salida de vista y lo reutiliza para los jugadores que reciben ese mismo aviso. También reduce el trabajo al buscar jugadores conectados y al escribir paquetes de movimiento. El protocolo y los destinatarios se mantienen.
- Los bots descartan antes el botín lejano y calculan en una sola pasada si acercarse al objeto los expone a una amenaza. Al buscar zonas para entrenar, evitan recorrer el terreno cuando el mapa carece de presas aptas. Se conservan los criterios de botín y de entrenamiento.
- SQLite y PostgreSQL leen del almacén los candidatos al Top hasta completar los puestos publicados. Se siguen excluyendo los personajes del staff y se incluyen los empates necesarios para ordenar el último puesto.
- En cuatro pasadas locales con 18 bots, el tiempo típico de una vuelta del servidor bajó de 0,149 a 0,099 ms. La CPU total del proceso varió entre pasadas.

### Reaparición de criaturas

- Retirar una criatura y decidir su reaparición ahora forman una sola operación. `/RMATA` programa el regreso para la próxima vuelta del servidor. `/MATA`, `/MASSKILL` y el retiro del centinela sacan a la criatura del ciclo de reaparición.
- Si el centinela recibe el identificador que usaba una criatura muerta, su retiro deja intacta la reaparición que ya estaba programada para esa criatura.

### Cliente de escritorio

- El minimapa se redibuja cuando cambia el mapa o el marcador. El cliente reutiliza el orden de los objetos del suelo y los cálculos de las barras del HUD mientras sus datos siguen iguales. Esto reduce el trabajo repetido al dibujar el juego, también en modo espectador.
- La descarga de un archivo del juego en un solo bloque evita una copia extra en memoria. La verificación de firma se mantiene activa.

### Cómo actualizar

- Si jugás con el cliente de escritorio, aceptá el aviso para instalar **1.0.36** o bajá el instalador de esta release.
- Si hosteás, actualizá también el **servidor a 1.0.36** y conservá tu `Server.ini` y tu carpeta `data`. La app y el servidor deben usar la misma versión.

## 1.0.35 (2026-11-18)

### Botín de criaturas

- Once anillos y sortijas usan la probabilidad indicada para cada criatura. Por ejemplo, el anillo del Bardo que deja el murciélago pasa del 50 % al 0,5 %. Los anillos de Comercio y Carisma y el colmillo de lobo conservan su frecuencia.
- El oso pardo deja siempre su piel y la tortuga gigante deja siempre su escudo, si hay lugar en el piso. La piel de lobo y el pollo ya eran drops garantizados.
- Los bots comprueban si pueden guardar un montón antes de caminar a buscarlo. Con la mochila llena todavía pueden levantar oro o completar una pila compatible.

### Entrenamiento de bots

- Los bots de combate tienen en cuenta la franja recomendada para zonas como Catacumbas y Marabel desde el nivel 20, Veriil desde el 30 y Zero y Cristal desde el 40. La preferencia se aplica entre destinos cercanos con rendimiento comparable. Para elegirlos, los bots siguen considerando el peligro, los requisitos de entrada y la posibilidad de regresar a reponer suministros.
- Si ya están en una mazmorra con presas adecuadas, pueden seguir entrenando ahí. En la comparación de campo se redujo el botín visible, pero todavía queda por comprobar si los bots llegan con más frecuencia a las zonas recomendadas.

### Top del servidor y descargas

- La tabla de posiciones, la lista de conectados y la página de descargas adoptan el estilo Hierro y brasa del juego. En pantallas chicas, la tabla de posiciones se desplaza de costado dentro de su recuadro.

### Cómo actualizar

- Si jugás desde la app de escritorio, aceptá el aviso de actualización o bajá el instalador de esta release.
- Si hosteás, actualizá el servidor a **1.0.35** y conservá tu `Server.ini` y tu carpeta `data`. El cliente y el servidor tienen que usar la misma versión.

## 1.0.34 (2026-11-18)

### Entrenamiento en mazmorras

- Los bots de combate de nivel 20 a 24 pueden elegir **Minas Thyr** para entrenar con los goblins. Antes de entrar comprueban que tienen pociones y que pueden llegar al sector de caza y volver por una ruta que bordea las zonas de las arañas gigantes.

### Encuentros entre facciones

- En zonas PvP, los bots interrumpen la caza o la recolección al ver a un rival cerca. Si pueden pelear, lo enfrentan. Si les faltan recursos o detectan que el rival los supera en más de cinco niveles, se alejan.
- La reacción se basa en la facción visible del personaje y se aplica a bots y jugadores. Los aliados y los fantasmas quedan fuera de esta prioridad.

### Cómo actualizar

- Si jugás con el cliente de escritorio, aceptá la actualización a **1.0.34** cuando la app te avise, o descargá el instalador de esta release.
- Si hosteás, actualizá también el **servidor a 1.0.34** y conservá tu `Server.ini` y la carpeta `data`. Para entrar al juego, la app y el servidor tienen que estar en la misma versión.

## 1.0.33 (2026-11-17)

### Modo espectador para GM

- Ingresá con tu cuenta y elegí **Modo espectador** en la lista de personajes. Escribí el nombre de un jugador o bot conectado. Tu personaje queda fuera del mundo y la cámara sigue al observado al caminar o cambiar de mapa.
- Usá las flechas del cartel para pasar al personaje anterior o siguiente en orden alfabético. Con **Dejar de observar** o Escape volvés a la selección. Si ya estás jugando con tu GM, también podés usar `/espectar <nombre>`.
- El servidor comprueba los permisos del GM. Las cuentas de jugadores comunes siguen entrando por la selección de personajes.

### Hechizos y mascotas

- Tus hechizos ofensivos saltan a tu propia mascota al elegir el blanco. Si se cruza delante de la criatura a la que apuntás o comparte su baldosa, podés atacar a la criatura sin lastimarla. Tu mascota tampoco recibe daño de tus hechizos de área y sigue pudiendo recibir tus curas.

### Pasajes entre ciudades

- Hay **92 rutas entre 11 ciudades**. Los vendedores imperiales ofrecen destinos imperiales y neutrales. Los republicanos ofrecen destinos republicanos y neutrales. Los neutrales atienden a todos y venden pasajes a las demás ciudades de los tres grupos.
- En **Ullathorpe** podés comprar pasajes junto a la puerta sur, donde está el viajero. También podés viajar hacia Ullathorpe. El pasaje de **Arghâl a Banderbill** ahora llega a Banderbill.
- Los cruces de agua siguen pidiendo **80 puntos de Navegación** por defecto. Los viajes dentro de la misma tierra se pueden hacer sin puntos de Navegación. Los bots también buscan pasajes en los mostradores que los atienden.
- Se conservan los precios base de los pasajes que ya existían. Los nuevos toman el precio del recorrido de vuelta si existe. Para los demás, el precio base es de 1.500 de oro por tierra o 12.000 al cruzar agua.

### Cómo actualizar

- Si usás el cliente de escritorio, aceptá la actualización a **1.0.33** y cerrá la app cuando te lo pida. También podés descargar el instalador de esta release.
- Si hosteás, actualizá el **servidor a 1.0.33** y conservá tu `Server.ini` y la carpeta `data`. La app no instala el servidor. Para entrar, el cliente y el servidor tienen que estar en la misma versión.

## 1.0.32 (2026-11-17)

### Estado y nombre del servidor

- Cuando un servidor se apaga o deja de responder, la lista lo muestra con el punto rojo y el texto no disponible. El botón Entrar queda deshabilitado hasta que vuelva a estar disponible.
- Se conserva el último nombre que anunció el servidor, incluso al cerrar y volver a abrir el menú. Ya no se reemplaza por la dirección IP al recibir una respuesta de error.
- Antes, cualquier respuesta HTTP se interpretaba como un servidor encendido: una página de error del intermediario podía dejarlo verde y borrar el nombre. Ahora se comprueban los datos del juego antes de marcarlo disponible. También funciona con la página pública de jugadores deshabilitada.
- Al volver a responder, el servidor pasa a verde y permite ingresar. Si quien hostea cambió su nombre, la lista muestra el nuevo. Una consulta anterior que llegue tarde no puede sobrescribir el estado más reciente.

### Avisos de conexión y firma

- Si el servidor cae al intentar entrar o mientras se comprueba su cliente, la app avisa que está apagado o no disponible. Ya no presenta esa caída como una firma inválida o un cliente modificado.
- La verificación de la firma sigue activa: un cliente modificado o sin una firma válida continúa bloqueado.

### Cómo actualizar

- Jugadores y tester: aceptá la actualización de la app y cerrala para instalarla, o usá Actualizar ahora. También podés instalar el cliente de esta release manualmente.
- Quien hostea: actualizá también el paquete del servidor a la 1.0.32, conservando tu configuración y el mundo en data. Aunque esta corrección es del cliente, el control de versiones exige que ambos tengan la misma versión. La actualización de la app no actualiza el servidor.

## 1.0.31 (2026-11-17)

### Cliente y servidor de la misma versión

- Desde esta versión, el servidor exige que la app de escritorio y el juego que carga correspondan a su misma versión publicada. Un cliente anterior no puede ingresar a un servidor actualizado; tampoco puede ingresar uno más nuevo a este servidor sin que coincidan las versiones.
- Antes, el juego seguía anunciando 1.0.0 y el control dependía de una opción del Server.ini que venía vacía. Por eso podían ingresar clientes de versiones diferentes. Ahora ambos lados usan la versión de la release y el servidor la comprueba antes de procesar el ingreso.
- Se eliminó la opción Version del Server.ini: quien hostea ya no tiene que cambiar ese número en cada actualización. Un valor que haya quedado en un INI viejo no cambia ni desactiva el control.

### Aviso antes de entrar

- La app comprueba la versión antes de cargar el juego y muestra cuál necesita el servidor y cuál tenés instalada. Esto funciona desde la lista de servidores y desde los accesos directos.
- Una diferencia de versión se avisa como tal, en lugar de confundirse con un problema de firma del cliente.

### Cómo recibir la actualización

- Jugadores y tester: aceptá la actualización de la app y cerrala para completar la instalación, o usá Actualizar ahora. Si actualizás a mano, descargá el instalador de esta release y volvé a abrir el juego.
- Quien hostea: actualizá también el paquete del servidor a la 1.0.31, conservando tu Server.ini y el mundo en data. Actualizar la app no actualiza el servidor. Para entrar a un servidor 1.0.31 hace falta la app 1.0.31.
- El nuevo control lo aplica un servidor que ya tenga esta corrección; instalar la app nueva no cambia las reglas de un servidor que siga ejecutando una versión anterior.

## 1.0.30 (2026-11-17)

- El tope de FPS que viene de fábrica se llama según el monitor y muestra los Hz de tu pantalla: el juego dibuja a ese ritmo.

## 1.0.29 (2026-11-17)

- Vuelve el VSync en el juego de escritorio, como antes de la 1.0.24: sin límite va al refresco de tu monitor y los topes de FPS dan exacto. Sale la opción monitor, que ya no hace falta.
- El contador de FPS cuenta los cuadros reales del último segundo: con algunos topes marcaba de más.

## 1.0.28 (2026-11-16)

- El familiar dice cuánta experiencia le falta para subir de nivel: al hacerle clic, en el panel de estadísticas y en /est, que ahora también muestra su nivel, su vida y su golpe.

## 1.0.27 (2026-11-16)

- El tope de FPS sin límite ya no tiene techo: con el VSync apagado dibuja todo lo que da la PC. El que viene por defecto sigue siendo el del monitor.
- El tope de FPS monitor también está en las Opciones del menú de la app, por defecto y con los Hz de tu pantalla.

## 1.0.26 (2026-11-16)

- Nuevo tope de FPS "monitor", que viene por defecto: el juego dibuja al refresco de tu pantalla. "Sin límite" sigue tirando todo lo que da la PC, hasta 360.

## 1.0.25 (2026-11-16)

- Los bots de nivel 20 en adelante ponen primero sus puntos de habilidad en Navegación y Equitación, también los que usan magia o tienen oficio, así llegan a comprarse la montura.
- La Montura de Nigromante es sólo para esa clase y ya no la monta el orco: la de razas altas, humanos, elfos y drows; la de bajas, enanos y gnomos.

## 1.0.24 (2026-11-16)

- Los bots ya no eligen para entrenar una cueva que todavía no los deja entrar por su nivel.
- Los bots de nivel 20 en adelante juntan Navegación y Equitación, cruzan a Tiama con un pase del pirata de Rinkel y se compran la montura de su raza; montan afuera y se bajan en las cuevas.
- La tecla Escape abre las Opciones (y cierra la ventana de inventario o conjuros si está abierta).
- El nivel, al lado de la barra de experiencia, se lee bien: una chapa cuadrada con el número centrado.
- El pirata del puerto de Rinkel vende pases que se pueden usar, también el que lleva a Tiama.
- En el juego de escritorio el VSync viene apagado, y se puede prender en Opciones, Video (vale la próxima vez que abras el juego).

## 1.0.23 (2026-11-16)

- A los de tu mismo bando se los puede atacar, y el que ataca se vuelve renegado: un imperial que le pega a otro imperial, o un republicano a otro republicano. Pelear contra el otro bando ya no te cambia la facción.
- El renegado que quiere volver pide el perdón con el sacerdote: clic sobre el de una ciudad imperial y /perdón para ser ciudadano imperial, o sobre el de una republicana para ser republicano. El primer perdón es gratis y los siguientes cuestan 100.001 de oro, también en Rinkel. Esa ciudad pasa a ser tu hogar, y se puede uno solo por nivel.

## 1.0.22 (2026-11-15)

- Nuevo estilo para toda la interfaz, la moderna y la clásica: hierro oscuro con un solo color de acento, letras nuevas y sin brillos ni degradés. El ingreso, el comercio, el banco y las opciones lo toman también.
- El menú de la app de escritorio tiene el mismo estilo que el juego.
- Cada server tiene su propio nombre, que pone quien lo hostea (Server.ini, Nombre=): en la lista de la app aparece solo al agregar la dirección, también en los que ya tenías guardados.

## 1.0.21 (2026-11-15)

- La runa de teletransportación anda también estando muerto, como en el original.
- Comandos nuevos en el chat: /centinela con el código para contestarle al centinela, y /gm con tu mensaje para pedir ayuda.
- Las teclas que reasignás se mantienen igual al volver a abrir el juego.
- La ventana del inventario y los conjuros vuelve a quedar adentro de la pantalla si la achicás.
- El familiar vuelve solo cuando salís de una ciudad, y su vida se muestra al día mientras pelea.
- Trabajar se corta si te ponés a meditar o a descansar, y el descanso junto a la fogata se corta al viajar.
- Lo que se cae al piso ya no queda en paredes ni en lugares a los que no se llega.
- Divorciarse también le quita la pareja al otro aunque no esté conectado.
- Si el líder de un clan se enlista en una facción, el clan abre elecciones para elegir uno nuevo.
- Un personaje que está en un clan o casado no se puede borrar hasta que salga del clan o se divorcie.
- Ni la runa ni volver al hogar sacan a un preso de la cárcel.
- Al cambiar la contraseña se echa a quien estuviera usando la cuenta con la anterior, aunque esté entrando en ese momento.
- El doble clic sobre una puerta ya no activa un pozo o unas ramitas que estén al lado.
- Arreglos en el panel de administración, los backups y la actualización del servidor y de la app en Linux.

## 1.0.20 (2026-11-14)

- Nueva interfaz moderna, que viene por defecto: las barras, los atajos y el mapa van sobre el juego, y el inventario y los conjuros se abren en una ventana con la B y la H. La de antes, con el panel a la derecha, se elige en Opciones → Juego → Interfaz.
- Ya se le puede tirar un hechizo al que está parado justo arriba tuyo: antes el clic te elegía a vos.
- Actualizar el servidor anda también desde un panel que corre cada servidor con su propia cuenta.

## 1.0.19 (2026-11-13)

- Al morir, una pregunta ofrece volver como fantasma a tu hogar, la última ciudad que elegiste con el sacerdote. Si decís que no, te quedás donde caíste y la runa sigue andando como siempre.
- El /EST se ve en colores, y cada dado dice de qué atributo es.
- Apuntar un hechizo, el arco o un oficio a una baldosa fuera de alcance avisa que el objetivo está muy lejos, y ya no se registra como trampa.
- Los personajes que se veían sin cabeza la recuperan al entrar, y al crear un personaje ya no se ofrecen esas caras.

## 1.0.18 (2026-11-13)

- Nueva opción en Opciones → Juego para ver el alcance de los hechizos al apuntar. Viene apagada.

## 1.0.17 (2026-11-13)

- La aplicación de escritorio pregunta antes de abrir un enlace que viene de un servidor.
- Los bots que quedan en una región sin salida a pie también miran la runa mientras cazan.

## 1.0.16 (2026-11-12)

- El servidor usa .NET 10.0.15, con las correcciones de seguridad de noviembre.
- La aplicación de escritorio usa Electron 44.11.3.
- La aplicación de escritorio solo acepta pedidos del menú desde el propio menú.

## 1.0.15 (2026-11-12)

- Los bots de nivel alto ya no dejan una mazmorra donde cazan bien para ir a un campo que rinde menos.
- Los bots que quedan en una región de la que no se vuelve a pie usan la runa para ir a cazar a un lugar mejor desde su hogar.

## 1.0.14 (2026-11-12)

- Una cuenta con diez contraseñas equivocadas en quince minutos queda frenada quince minutos, salvo desde la conexión de su último ingreso.
- Al cambiar la contraseña se cierran las otras sesiones de la cuenta.
- Al quitarle el rango a un miembro del staff conectado, el panel lo desconecta.
- Al entrar o borrar un personaje se confirma que siga siendo de la cuenta.
- El actualizador del servidor rechaza paquetes con enlaces.
- Los backups no incluyen el temporal del token del panel, y los paquetes no llevan bases de datos locales.
- Correcciones menores en el panel, `/SETINIVAR` y la aceptación de aspirantes a un clan.

## 1.0.13 (2026-11-11)

- El panel aplica las bajas y degradaciones de staff aunque el nombre figure con un prefijo heredado.
- El límite de conexiones IPv6 agrupa correctamente las direcciones de una misma red `/64`.
- El actualizador del servidor rechaza rutas inválidas en el manifiesto firmado y conserva la compatibilidad con la 1.0.12.
- El `.env` local de Docker Compose queda fuera de las imágenes y los paquetes portables.

## 1.0.12 (2026-11-11)

- Los bots siguen buscando pociones de vida o antídotos cuando pasan por un mercader que no tiene lo que necesitan.

## 1.0.11 (2026-11-10)

- Vuelve la música del Argentum Online original: cada ciudad, mazmorra, bosque y mar con su tema de siempre (Ullathorpe, Nix, Banderbill, Lindos, Arghâl, Nueva Esperanza, Newbie, Veriil, Dragon, Marabel, el Infierno, el cementerio, los bosques élficos y los mares).
- Sale la música de bandas sonoras comerciales; en las tierras heladas y con los orcos suenan temas de libre uso.
- Donde hay varios temas, se turnan.
- Toda la música suena con el mismo volumen.


## 1.0.10 (2026-11-08)

- Desde nivel 20, los bots de combate buscan mazmorras con criaturas acordes a su nivel, equipo y pociones. Si hace falta, entrenan en el campo.
- Desde nivel 40, los bots de oficio priorizan retomar la recolección o la fabricación entre tandas productivas.
- El panel de administración muestra la facción de cada personaje en «Jugadores online».


## 1.0.9 (2026-11-08)

- El juego se llama AO 2027. El menú, el ingreso y el cliente tienen el nuevo logo y escudo.
- El código y las descargas oficiales se reúnen en el mismo repositorio. Si venís de CoverAO, descargá AO 2027 una vez desde el nuevo repo para recibir las próximas actualizaciones.

## 1.0.8 (2026-11-08)
Acceso desde la app de escritorio y correcciones de seguridad y guardado.

- Para jugar, agregá el servidor en la app de CoverAO. En el navegador vas a ver la descarga y la dirección para copiar.
- La recuperación de cuentas conserva el límite de intentos aunque se corte la conexión durante la verificación.
- La app y el motor de base de datos incluyen actualizaciones de seguridad. El servidor informa si un backup no pudo esperar los guardados pendientes.
- Una entrega de subasta queda pendiente si la bóveda está llena y se guarda cuando el objeto entra. El mensaje de bienvenida enlaza al repositorio público de descargas.


## 1.0.7 (2026-11-08)
Compañeros con roles de combate, oficios que siguen la demanda y metas que se completan en partida.

- El clérigo consulta tu ficha y puede curarte si tiene maná de sobra. El cazador con arco toma distancia para disparar y el guerrero puede interceptar una criatura que te persigue.
- Los compañeros avisan por susurro cuando les falta maná para curarte o cuando deciden retirarse.
- Los mineros y herreros ajustan sus decisiones según las ventas y los vencimientos recientes en subastas.
- Al nivel 50, la meta de equipo se completa al ponerse la pieza elegida. La de facción se completa cuando el servidor confirma el ascenso.


## 1.0.6 (2026-11-07)
Mejoras en la charla, el acompañamiento y la progresión de los bots.

- Los bots entienden mensajes como `dnd tas` y `veni a cazar`. Pueden contar su nivel, clase, oficio y mapa por susurro o en la charla local.
- Al acompañarte, ayudan contra la criatura que te vieron atacar. Podés decirles `espera` o `segui`. Postergan las compras opcionales durante la salida.
- En PvP recuerdan al agresor reciente aunque también reciban daño de una criatura o del veneno. Si no pueden defenderse, intentan ponerse a salvo.
- Los herreros pueden usar sus materiales sobrantes para fabricar mientras esperan los insumos de un encargo.
- Al nivel 50 pueden ahorrar para equipo, buscar un rango de facción o abastecer las subastas. Su progreso se guarda y podés consultarlo con `tu meta`.


## 1.0.5 (2026-11-04)
Minería, herrería, comercio entre bots y correcciones de los rangos de facción.

### Los bots

- **Los mineros buscan yacimientos, extraen mineral, lo llevan a la fragua y venden lingotes en subastas**. Abren las puertas necesarias y priorizan entregar la carga antes de buscar mejoras de equipo.
- **Los herreros compran los materiales de una receta, los retiran del banco, fabrican y publican el equipo sobrante**. Conservan su equipo personal y limitan la producción pendiente de venta.
- **Los bots pueden comprar lingotes y equipo de herrería a otros bots**, con precios ligados al costo de los materiales.
- **Al nivel 50 siguen valorando las bajas y el oro de la caza**. Se equipan la armadura al entrar y reconocen las mejoras de nudillos.
- **Se corrigió el acceso al subastador y al banco de Nix**. Los transportistas también rodean mejor a las criaturas peligrosas.
- **Los personajes de bots existentes conservan su clase**, y la población incorpora los oficios que falten sin reemplazar sus personajes guardados.

### Facciones

- **Corregidos los requisitos y títulos de los rangos de Armada Imperial, Fuerzas del Caos y Milicia Republicana**.
- **Las armaduras de segunda jerarquía se entregan desde Elite Real (700 bajas), Caballero Negro (1.100) y Soldado de la República (500)**. Se conservan sus defensas actuales.
- **Los bots cobran los ascensos acumulados al visitar al líder**, y las misiones indican las bajas que faltan para el siguiente rango.


## 1.0.4 (2026-11-04)
Mejoras del acompañamiento, los primeros pasos y los controles del juego.

### Los bots

- **Recalculan el seguimiento cuando cambiás de posición o salís de su vista**, sin seguir caminando hacia el lugar anterior ni contar ese cambio como un camino fallido.

### Juego

- **El libro de conjuros selecciona un hechizo disponible al entrar**. Lanzar, F y los atajos de la barra mantienen la misma selección visible.
- **Escape cancela el apuntado** de magia, arco o trabajo. Morir o desconectarse también lo cancela.
- **Al morir aparece una indicación para resucitar** y, al volver a la vida, un recordatorio para equipar la ropa y recuperar energía.
- **La tienda muestra cuánto oro llevás y los motivos de rechazo dentro de su ventana**, para que no queden escondidos detrás.
- **La ficha del inventario se actualiza al equipar, desequipar, consumir o quitar objetos**, sin tener que volver a pasar el mouse.


## 1.0.3 (2026-11-02)
Correcciones del acompañamiento y de la actualización de la app.

### Los bots

- **La despedida detiene el acompañamiento sin un paso adicional** hacia el destino anterior.

### App de Linux

- **Al elegir «Actualizar ahora», la app vuelve a abrirse después de instalar la actualización**, conservando la configuración.
- **Si venís de la versión 1.0.2 o anterior y la app no vuelve a abrirse al actualizar**, abrí el AppImage manualmente una vez. Las próximas actualizaciones ya usarán esta corrección.


## 1.0.2 (2026-11-02)
Mejoras de comportamiento y recuperación de los bots.

### Los bots

- **Se curan y siguen decidiendo cómo pelear**: pueden devolver el golpe o retirarse con la vida crítica, y usar una poción azul para volver a lanzar magia.
- **Eligen hechizos adecuados para cada blanco y sus recursos**, conservan las curas que funcionaron aunque después reciban daño y pueden apuntar con seguridad en el borde del mapa.
- **Se rearman si los desarman durante una pelea** y dejan de perseguir a un rival que murió, cambió de bando o salió del mapa.
- **Priorizan al agresor identificado en los avisos de combate**, aunque haya otro enemigo más cerca.
- **Reintentan el aprendizaje de pergaminos ante fallos temporales** y evitan comprar otra copia de un hechizo cuyo pergamino ya llevan.
- **Conservan los retiros de subastas que no entraron en la mochila** y las compras que todavía debe entregar el Centro, incluidos los pergaminos.
- **Las despedidas y reinvitaciones cancelan las respuestas y los recorridos anteriores** para acompañar a la persona que corresponde. También pueden seguirte entre mapas por una salida que acaban de verte cruzar, si la ruta es segura.
- **La recuperación tras morir espera y busca al sacerdote visible**, con una salida de regreso si no logra encontrarlo; se corrigió un bloqueo que repetía decisiones sin avanzar.

### Juego

- **Los empujones de criaturas refrescan la zona visible del personaje desplazado**, para que reciba a quienes entran en su vista, incluido el sacerdote al buscar resucitar.


## 1.0.1 (2026-11-02)
Lo nuevo desde el paquete del 23 de octubre.

### Juego

- **Los nombres configurados para el staff quedan reservados**: no se pueden elegir al crear un personaje ni liberar borrando al que todavía tiene rango.
- **Lo que se cae al morir se guarda antes de que otro jugador pueda recogerlo**, en los servidores que conservan los objetos del suelo al reiniciar.
- **Corregidas las devoluciones de transferencias fallidas al apagar el servidor**, también si el emisor se desconectó o la devolución esperaba otra transferencia pendiente.

### Para el que hostea

- **Si una escucha del servidor falla o termina antes de tiempo, se detecta y se inicia el apagado ordenado**, con el motivo en la consola.
- **El rescate de la base conserva los pedidos pendientes hasta terminar de aplicarlos** y espera si un archivo bloqueado impide actualizarlo o retirarlo.
- **Los guardados viejos reemplazados salen de la cola**. Si se acumulan demasiados pedidos, el servidor deja de aceptar acciones nuevas y se apaga guardando lo pendiente para recuperarlo al arrancar.


## 1.0.0 (2026-10-20)
Lo nuevo desde el paquete del 14 de octubre.

### Los bots

- **Cazan bastante más rápido**: de un cuarto más de experiencia por minuto en todos los niveles.
- **Los que pegan fuerte con el arma pelean con el arma** aunque sepan magia: el hechizo queda para cuando saca más.
- **Los que pelean con magia toman pociones azules** en vez de sentarse a meditar después de cada criatura.
- **Sin nada a la vista van a donde nace lo que cazan**, en vez de dar vueltas al azar.
- **Eligen la presa que más rinde**: el Zombi antes que el Esqueleto que tienen al lado.
- **Al irse a dormir en el campo, si no hay nada cerca, se van ahí mismo** en vez de caminar hasta la ciudad.
- **Un bot que no pudo entrar una vez no se queda afuera**: antes probaba crear la cuenta que ya tenía y se rendía.
- **Si la runa los deja en un pueblo con tienda, compran ahí** en vez de volver caminando un rato después.
- **El que revive sin oro encima va al banquero a mirar lo que guardó** y compra con eso, en vez de quedarse parado en la ciudad.
- **Al morir ya no esperan para volver a comprar** lo que se les cayó.
- **Cuando van a algún lado caminan como alguien con la tecla apretada**: viajando y persiguiendo ya no van a su paso de paseo.
- **El que muere y queda desnudo, si le alcanza, va primero a comprarse ropa**, y en el banco dejan guardado lo justo para eso.
- **Si no pudieron pagar pociones o antídoto, no vuelven al mostrador con la misma plata.**
- **Los que pelean con gente usan Inmovilizar y Remover parálisis**: quietan al rival antes de pegarle y se sacan la parálisis.
- **Contestan cuando les hablan**: un susurro, o la charla que los nombra. No contestan todo ni enseguida, y a un insulto no le contestan.
- **Cazan con vos si los invitás**: decile a un bot que tengas a la vista "vamos?" o "cazamos?" y te acompaña un rato, pegándole a lo que peleás.
- **Comercian en el Centro de Subastas**: publican el equipo que ya no usan más barato que el mercader, y compran lo que les sirve si alguien lo pone a buen precio.

### Juego

- **Navegando o montado, el barco y la montura te defienden también de las criaturas**, como en el original: antes sólo contaban contra otros jugadores.
- **Al fundir salen los lingotes por tanda que corresponden a tu nivel**: en algunos niveles salía uno menos.
- **Morir te saca la invisibilidad**: el que moría invisible seguía así como fantasma.
- **Ofertar, comprar en el Centro de Subastas o tirar algo al piso queda guardado enseguida**, así una caída del server no lo deshace.
- **Lo que pasa de mano se guarda entero o no se guarda**: una transferencia, una carta con adjunto, un robo, una subasta, lo que levantás o tirás y lo que se te cae al morir. Una caída del server en el medio ya no duplica ni pierde nada.
- **El que muere de frío, veneno o fuego queda muerto**: la curación de esa misma vuelta le devolvía vida sin resucitar.
- **Crear un personaje con la cuenta ya jugando se rechaza**, como entrar con otro.
- **El límite de mensajes del chat respeta lo que dice el Server.ini**: antes cualquier valor entre uno y cinco segundos daba un mensaje por segundo.

### Cliente

- **El juego arranca aunque el navegador no deje guardar preferencias**, y si el server no contesta la configuración, a los 5 segundos sigue con la de siempre.
- **El €, las comillas tipográficas y los acentos de otros idiomas se mandan y se ven como en el server.**
- **La app de escritorio sólo abre páginas firmadas del juego.**
- **La app de escritorio también para Linux**: un solo archivo (CoverAO-x86_64.AppImage) que se abre sin instalar nada y se actualiza solo, como la de Windows.

### Para el que hostea

- **Un archivo de la data dañado dice cuál es** al arrancar, y el puerto del Server.ini se acota a lo que el server puede abrir.
- **Con --tls y un certificado que no carga, el server no arranca**: antes seguía sin cifrar.
- **Si un puerto no se puede abrir, el server se apaga y dice cuál**, en vez de seguir andando sin él.
- **Con la base caída, el archivo de rescate se queda hasta que entra todo lo que guarda**, y los guardados repetidos de un mismo personaje no se acumulan.
- **El cambio de clave rechaza los pedidos que no son cambiar ni recuperar**: por ahí se probaban códigos de recuperación sin el tope por cuenta.
- **Con Docker entra también la app de escritorio**: la imagen se arma desde el paquete de Linux, que ahora trae su Dockerfile y su docker-compose.yml, con el cliente firmado.


## 1.0.0 (2026-10-14)
Lo nuevo desde el paquete del 13 de octubre.

### Juego

- **Los bots que cazan del lado de Orac vuelven a casa con la runa** cuando desde su hogar tienen un lugar que rinde bastante más:
  ese lado no tiene salida a pie, y se quedaban cazando arañas.

### Para el que hostea

- **Importar avisa también el personaje cortado a mitad de los amigos, las cartas o las habilidades**, no sólo el que perdió
  secciones enteras.
- **Importar a una base de Postgres sin cuentas ya no borra las IPs baneadas desde el panel**: se suman a las que se importan.
- **Cuando muchos jugadores entran a la vez, el server comprime cada archivo del juego una sola vez.**


## 1.0.0 (2026-10-13)
Lo nuevo desde el paquete del 13 de octubre.

### Cuentas y personajes

- **El código de recuperación de las cuentas que vienen del server viejo vuelve a andar** después de entrar con ellas: se
  rompía al primer ingreso.
- **Cinco códigos de recuperación equivocados cierran la recuperación de esa cuenta por una hora.** Entrar con la contraseña
  sigue andando.
- **La lista de personajes te espera diez minutos**: a los treinta segundos te sacaba y el juego volvía a entrar solo,
  mandando la contraseña otra vez.
- **Un personaje baneado no se puede borrar, ni uno con algo en el Centro de Subastas**, y al borrar uno se va su correo: el
  que se creaba después con el mismo nombre se quedaba con todo eso.

### Juego

- **Un clan nuevo con el nombre de uno que se cerró ya no hereda sus guerras.**
- **El centinela ya no interroga a los bots**, no le repite la clave al que contesta mal, y a la tercera clave equivocada
  manda preso.
- **Transferir oro, robar y retirar el adjunto de una carta se guardan en el acto.**

### Para los GMs

- **/ACC, /RACC y /RELOADSINI ya no los usan los Consejeros ni los SemiDioses**, como en el original. Un SemiDios tampoco ve a
  los Dioses ni a los Admins con /INFO, /NICK2IP e /IP2NICK.
- **/INFO muestra el bando y los ciudadanos y renegados matados**: iban siempre en cero.
- **El /LLUVIA dura hasta el próximo cambio del clima**: después el clima vuelve a cambiar solo.

### La app

- **La app sólo carga el juego de un server con el cliente firmado**, también si se entra desde el Top de la lista, y no baja
  archivos de ningún server.

### Para el que hostea

- **`actualizar` no sigue si hay un server prendido que no puede ver**, ni si el backup previo salió incompleto (salvo con
  `--forzar`). Si algo falla a mitad de camino, dice qué quedó hecho, y otra corrida lo termina.
- **El token del panel queda en `data/admin-token.txt`**, y el panel se alcanza también con Docker (publicado sólo en
  `127.0.0.1`) y con `coverao.service`.
- **El panel ya no tiene "Apagar sin guardar"**: apagar siempre guarda a los conectados, y lo hacía igual.
- **En Linux, los archivos del server se crean sólo para su usuario**, y la imagen de Docker trae la página de estado y la de
  descarga.
- **Con la base caída, lo que espera para guardarse se vuelca a `data/` cada 30 segundos**: un corte de luz ya no se lleva todo
  lo que pasó mientras la base no respondía.
- **Los bots vuelven solos después de un mantenimiento**, y si un jugador se queda con el nombre de uno, entra otro en su lugar.


## 1.0.0 (2026-10-09)
Lo nuevo desde el paquete del 6 de octubre.

### Facciones

- **Al enlistarse en la Armada, la Milicia o el Caos, el enlistador te da tus vestimentas** del bando (la de tu clase, o la de
  enanos y gnomos) y te dice su bienvenida, como en el original. El que estaba en un clan queda afuera del clan.
- **Los guardias del Caos ya no atacan a los renegados**: el renegado es el que se enlista con el Demonio, y antes no
  llegaba vivo a la Fortaleza. El que hostea lo puede cambiar en el Server.ini (`GuardiasDelCaosAtacanA`).

### Combate y magia

- **Balance de tres clases**: el Nigromante pega con hechizos un poco menos que el Mago (como el Clérigo) y
  resiste algo la magia; el Gladiador acierta más golpes cuerpo a cuerpo, y él y el Mercenario resisten la
  magia como el Cazador.
- **Rematar una criatura con una puñalada ya no cobra el oro y el botín dos veces.**
- **Un mago que te tenía marcado ya no le tira hechizos a tu cadáver**: uno de daño te volvía a matar.
- **Prevención del mal tirada sobre alguien del otro bando se cobra**: dejaba al que la tiraba invisible gratis.

### Chat, mapa y pantalla

- **Al volver a conectarte después de crear la cuenta o el personaje, entrás**: el cliente repetía el alta y se quedaba colgado.
- **Pegar un texto muy largo en el chat ya no te desconecta**: sale el aviso de mensaje demasiado largo, como con
  cualquier mensaje largo.
- **El doble clic en el personaje al entrar ya no te puede echar del juego**: entra una sola vez.
- **El mapa del mundo ya no repite las uniones entre mapas**: cada pedazo muestra sólo lo suyo, y la costa de Nix, por ejemplo,
  ya no se ve doble.

- **Al mirar a alguien, la vida en rojo y el nivel en celeste**, separados con un espacio: "Ves a Lobo nivel 8 64% de vida".

### Comercio, banco y hogar

- **La bóveda y la tienda operan de cerca**: con la ventana abierta se seguía depositando, retirando, comprando y vendiendo desde
  cualquier parte del mapa. Ahora, a más de 10 baldosas del banquero o del mercader, la operación no sale.
- **No se retira de la bóveda más oro del que se puede llevar encima**, y una transferencia a alguien desconectado ya no se
  pierde si el server se apaga con la base caída.
- **El barco con el que navegás no se deposita, vende, subasta, manda ni destruye.**

- **La cantidad del comercio y de la bóveda vuelve a 1** cada vez que se abre una tienda o la bóveda, como en el
  original. Las flechitas de las cajas de cantidad ya no salen blancas.

### Para GMs y para el que hostea

- **El juego de escritorio sólo corre el cliente original**: cada server lo sirve firmado y, si alguien lo cambió, el juego no
  entra y lo dice.
- **`SoloEscritorio` en el Server.ini**: en 1, sólo se juega con el juego de escritorio. El navegador ve una página para bajarlo
  (con el enlace de `DescargaEscritorio`) y el puerto del protocolo clásico no se abre. Viene en 0.
- **El anticheat, por ahora, sólo anota**: ninguna trampa echa ni banea, todas quedan en `data/logs/trampas-*.log` y en
  el aviso a los GMs conectados. Para sancionar, `TrampasParaEchar` y `TrampasParaBanear` en el Server.ini (por ejemplo 3 y 6).
- **Cuenta como trampa todo lo que el cliente no puede mandar**: una ranura que no existe, una cantidad negativa, un
  rumbo inválido, una opción que no está en ningún botón.
- **Auditoría general del código**: se cerró el duplicador de la puñalada; el freno de intentos de login ya no se esquiva
  mandando muchos de golpe ni entrando con una cuenta propia; los topes por IP valen también al crear personaje; las
  elecciones de clan cuentan sólo los votos de los miembros actuales; `/EJECUTAR` no mata a un superior y `/ARMAR` es sólo de
  Dios.
- **`ProxyDeConfianza` en el Server.ini**: detrás de un reverse-proxy, la IP de cada jugador sale de la cabecera que agrega el
  proxy. Sin esto, todos los jugadores web tenían la misma IP y los topes por IP los frenaban a todos juntos.
- **La cuenta de prueba del modo `--fixture` no entra en un server de verdad**, el zip del paquete no lleva cuentas viejas
  importadas, el `Server.ini` del host no se pierde al republicar, y con una base vacía los personajes de los archivos se
  importan al arrancar.
- **Se cerró una trampa que dejaba a un personaje sin dibujar para los demás**, y tirar, destruir o mover al banco
  una cantidad de cero o menos ya no mueve nada.
- **`/banip` y `/darpun` andan desde el cliente web**: `/banip <IP o nombre> <motivo>` y `/darpun <nombre>@<puntos>`.
- **El juego de escritorio instalado no abre las herramientas de desarrollo.**
- **El juego de escritorio se actualiza solo** y, al actualizarse, muestra las novedades. También hay un botón Novedades en
  su menú, con las del último server en el que jugaste.
- **La página para bajar el juego de escritorio manda a la descarga oficial** si el que hostea no puso otra en
  `DescargaEscritorio`.
- **El server se actualiza con un comando**, con el server apagado: arrastrar el paquete nuevo sobre `Actualizar.bat`,
  `bash servidor.sh actualizar <paquete>` o `coverao.ps1 actualizar`. Verifica que el paquete sea del autor, hace un backup,
  reemplaza solo los archivos oficiales que no tocaste y deja tu `Server.ini` al día: tus valores, las claves nuevas con su
  explicación, y si algo fuera a cambiar cómo corre tu server, no lo toca.
- **El server avisa cuando hay una versión nueva** (`BuscarActualizaciones`, prendida) y **avisa las claves del `Server.ini`
  que no existen**: una mal escrita se ignoraba sin que nadie se enterara.
- **El que estaba jugando cuando el server se actualizó carga solo el cliente nuevo** al reconectar.
- **Desinstalar el juego de escritorio no deja nada**: ni sus datos ni una copia del instalador.
- **El juego de escritorio se abre una sola vez**: abrirlo de nuevo trae al frente el que ya está, y un acceso directo a un
  server entra ahí. Con dos abiertos se pisaban la lista de servers, las opciones y las cuentas recordadas.
- **En la lista de servers, uno por `http://` que no está en tu PC sale marcado "sin cifrar"**: la contraseña viaja legible.
- **`coverao.ps1 arranque` corre el server como `LOCAL SERVICE`**, no como SYSTEM, con permiso sólo sobre su carpeta y sus
  puertos. `sin-arranque` saca todo.
- **La clave que firma el cliente puede llevar contraseña** (`node desktop/firmar.js --poner-clave`), y `--copia` guarda una
  copia cifrada para el backup.
- **Con `Bots=96`, un nombre que ya es de un jugador lo reemplaza uno de reserva**: antes era un bot menos.
- **La vida de nivel 1, en el Server.ini** (`VidaInicial`): `original` (la de siempre: 15 más de 1 a la
  Constitución dividida 3, al azar), `fija` (20 para todos), `constitucion` (15 más la Constitución dividida 3,
  sin azar) o `clase` (10 más la vida que gana la clase al subir de nivel). El Server.ini de ejemplo la trae en
  `original`.
- **Los bots, entre dos caminos igual de largos, toman el que no cruza criaturas que no pueden cazar**: de Illiandor
  a cazar Cuervos van por el Puerto y no por los Lobos.
- **Los bots cazan con menos pausas**: buscando presa en el coto se quedan quietos poco entre paseo y paseo; en el pueblo
  siguen con el ritmo de siempre.
- **Los bots que empiezan viajan menos**: envenenados y con pociones siguen cazando hasta curarse con el antídoto o con un
  sacerdote que tengan a mano, no salen de viaje por una pieza de equipo de menos de 1000 monedas (salvo un arma),
  y si frenan para cazar algo, primero lo cazan.
- **Los bots se cuidan más del peligro**: acorralados, no se quedan peleando con lo que tienen pegado si a tres baldosas
  o menos hay otra criatura que los mata de dos golpes, salvo que no puedan moverse de la baldosa. Tampoco van a
  levantar un botín que queda a tres baldosas o menos de un peligro (ni, con la vida en rojo y sin pociones, de cualquier
  criatura que pega). Sin energía para pelear, en un mapa inseguro, se
  van caminando al pueblo más cercano que les vende pociones (o, si no hay, al mapa seguro) en vez de quedarse huyendo.
- **Los bots que fabrican viajan menos**: no van a dos mapas o más a fabricar si les quedan menos de seis puntos para
  llegar al tope de su nivel, salvo que lo que fabrican les haga falta.
- **Los bots pelean con gente y se enlistan**: desde nivel 20, en mapas inseguros, le pegan a bots y jugadores del bando
  enemigo a los que atacar no los vuelve criminales (renegados y Caos; los soldados, además, al ejército enemigo), y se
  defienden del que les pega. Con el nivel y las bajas que pide el enlistador entran a la Armada (los ciudadanos) o a la
  Milicia (los republicanos) y vuelven a cobrar la recompensa de cada rango. Algunos cazadores son agresivos: le pegan también
  a los civiles del otro bando, se vuelven renegados y a nivel 40 van a la Legión del Caos. Al enlistador van desde lejos,
  sin pisar las ciudades con guardias que los atacan, y si algo los corta en el camino vuelven a salir enseguida. Del lado de
  Orac, de donde no se sale caminando, vuelven primero a su hogar con la runa. A quien ya enfrentaron no lo vuelven a buscar
  por un rato, aunque si les pega se defienden. Y antes de salir a pegarle a alguien lo miran: si les lleva más de 5 niveles,
  no lo buscan.
- **Hasta 96 bots** (la clave `Bots`). Los que entran por primera vez lo hacen de a 6 cada 5 minutos, para no amontonarse
  en el pueblo de inicio.
- **Los bots abren la puerta que les da la salida**: si desde donde están no hay camino a otro mapa, abren la puerta que se
  lo da (en Lindos, la del teleporte a Illiandor). Y si un viaje se les agota esquivando peligros y les falta lo esencial,
  van caminando al pueblo como en el rescate.

## 1.0.0 (2026-10-06)
Lo nuevo desde el paquete del 5 de octubre.

### Chat, mapa y pantalla

- **Al crear el personaje se ven los atributos con los que nace**: la base de la clase, lo que suma o resta la raza y el
  total (por ejemplo, un Gnomo Mago: Fuerza 6 −5 = 1). Antes se veía sólo lo de la raza.

- **Opciones con pestañas, adentro del juego igual que en el menú**: Audio, Video, Juego y Controles, con interruptores y la
  ayuda debajo de cada opción. Son las mismas de antes, y las teclas se reasignan en la pestaña Controles.

### Combate y magia

- **La vida que se gana al subir de nivel, como en el original**: el Gladiador perdía 1 punto por nivel con
  Constitución impar, y en las demás clases la tirada alta salía un poco menos de lo que debía.

### Comercio, banco y hogar

- **El Centro de Subastas**: doble clic al Subastador. Se publica un objeto de la mochila con precio inicial,
  precio final opcional (para comprar directo) y una duración de 3 a 36 horas; el depósito es de 10 monedas por
  hora más el 1 % del precio. Uno solo para todo el mundo. El objeto ganado, el oro de la venta, lo que no se
  vendió y la oferta superada van a la bóveda, aunque estés desconectado.

### Para GMs y para el que hostea

- **El oro que se cae al morir, en el Server.ini** (`OroQueSeCaeAlMorir`): el que muere donde se cae el
  inventario y lleva esa cantidad o menos encima la pierde toda al piso; con más, no pierde nada. Es la regla
  del AO clásico. En 0 no se cae nunca; el Server.ini de ejemplo la trae en 100000.

- **Los bots guardan su oro en el banco**: con el oro que se cae al morir prendido, pasado el nivel de novato y
  al terminar las compras en un pueblo con banquero, el que lleva encima lo que se le caería deja en la bóveda lo
  que no necesita para la próxima compra, y lo retira cuando una compra lo pide.

- **Los bots que empiezan compran el antídoto** y ya no salen de compras cada minuto y medio desde un rincón del
  que sólo se sale por un mapa del que acaban de huir.

- **Los bots eligen mejor el equipo**: comparan las armas y las armaduras por su golpe o defensa mínimo y máximo
  (antes, sólo por el máximo, y algunos se compraban un arma que pegaba menos), y no viajan al pueblo por una pieza
  apenas mejor que la que tienen.

## 1.0.0 (2026-10-05)
Lo que se sumó entre el 24 de septiembre y el 5 de octubre: el juego de escritorio, los bots y lo que pidió el tester.

### Facciones y mundo

- **Los guardias de las ciudades atacan** a las facciones enemigas de su bando, te persiguen hasta que salís de
  la ciudad y después vuelven a su puesto. A los newbies (hasta nivel 15) no los tocan. Y al guardia que te
  ataca le podés pegar, y tus mascotas también.

- **Los guardias de Illiandor son todos republicanos.** Uno de sus Magos era imperial y, con los guardias que atacan,
  iba por los republicanos en su propia capital.

- **Los Sastres de Illiandor y de Suramei venden las Vestimentas de Enano y de Enana**, a 25: los de raza baja ya no tienen que ir hasta
  Rinkel o la Avanzada por la ropa más barata.

- **Los animales de las ciudades ya no te siguen**: el Gallo, la Vaca, el Cerdo, el Pato y otras criaturas tranquilas
  deambulan. En el original caminaban hacia vos como si te fueran a atacar.

- **Las puertas cerradas no se atraviesan.** Algunas de Tiama, Nueva Esperanza, Rinkel y Nix se podían cruzar
  hasta que alguien las abría y las cerraba.

- **Sin obstáculos invisibles**: 34 baldosas de 16 mapas frenaban sin nada dibujado encima, seis de ellas en el
  parque de Nix. Ahora se pasa.

### Combate y magia

- **Matar a otro jugador avisa como en el original**: a los dos, con la experiencia que ganaste. Si le llevás
  más de diez niveles, no hay aviso ni experiencia.

- **Atacar a una criatura con hechizos o flechas pide el modo combate.** La flecha que no pega no se gasta.
  Y tirar sin flechas te saca el arco, como en el original.

- **Salir y volver a entrar no cura**: si te desconectás paralizado o prendido fuego, volvés igual, como en el
  original.

- **La Espada Mata Dragones, como el original**: a un dragón le pega muchísimo más fuerte, a cualquier otra
  criatura le saca 1, y a una persona entre 22 y 35. Y el **Arco Caza Demonios** le pega de verdad al Demonio y
  al Demonio Abisal, y a lo demás 1.

- **El Brazalete del Ogro pega más fuerte** contra las criaturas, también con el arco, y la flecha suma la montura
  como el golpe. El Pendiente del Experto no suma nada, como en el original.

- **Más sonidos en la pelea**: el arco al acertar y al errar, y el golpe a otro jugador, que además deja sangre. Y
  la flecha que acierta le borra al blanco el efecto del hechizo que tenía encima, como en el original. Lo que le
  saca la flecha a una criatura aparece sobre tu personaje, como el número del golpe.

- **Pelear contra otro jugador, como el original**: el escudo también frena las flechas, y el ladrón, el bardo y el
  gladiador desarman también con el arco. Montado o en barco se pega más fuerte, y el barco o la montura de la víctima
  la cubren sólo donde tiene casco o armadura. Con hambre o sed no se apuñala, y el número del golpe te aparece sobre
  tu personaje.

- **Usar un arma arrojadiza pide objetivo**, como en el original: la Lanza, la Jabalina, las dagas arrojadizas y el
  Shuriken. Si no la tenés equipada o no estás en modo combate, te avisa.

- **Los hechizos se ven como en el original.** La mitad son de partículas, y cada uno muestra ahora las suyas en
  vez de unos puntitos iguales para todos, con la duración que corresponde; los de área también, y la meditación.
  Los demás efectos brillan en lugar de taparse con un borde negro, y los largos ya no se cortan. Los brillos de
  las armas y armaduras toman su color.

### Objetos y oficios

- **Fundir con el inventario lleno** tira los lingotes al piso, como en el original.

- **Tirar oro**: un clic en tu oro abre el cartel de cantidad. Cae en montones de 10.000 por las baldosas de
  alrededor, como en el original, y el tamaño del montón se cambia con `OroPorMonton` en el Server.ini.

- **La ropa de mujer es sólo para mujeres y la de hombre sólo para hombres**: las túnicas, para los dos. La
  mujer nace con la ropa de novato de mujer. Y cada montura pide el nivel, la clase y la raza de su ficha: el
  huargo, sólo orcos.

- **Menos texto en la consola**: asignar habilidades y reordenar la bóveda ya no escriben nada, como en el
  original. Y trabajando, el aviso de que no conseguiste nada sale una sola vez por racha.

- **Botánica con sus textos**: «¡Has obtenido raíces!» al juntar y «¡No has obtenido raices!» al fallar.

### Comercio, banco y hogar

- **Fundar un clan se anuncia a todo el servidor**, con su sonido, y se lleva las gemas si las tenés.

- **Los clanes, como en el original**: aceptar, echar o irse se avisa a todo el clan, con su sonido; aceptar mira
  que tu facción cuadre con la del clan; cualquier miembro puede rechazar una solicitud, y si el rechazado no
  estaba conectado, lee el motivo al entrar.

- **La diplomacia de los clanes, como en el original**: la guerra se avisa a los dos clanes con su sonido, las
  propuestas de paz o alianza le llegan al otro líder en su lista, y firmarlas o rechazarlas se avisa a los dos. Los
  newbies no pueden pedir entrar a un clan, y para cerrar uno hay que quedarse solo.

- **El correo, como en el original**: al que recibe una carta se le avisa que la lea en un buzón, podés mandarte
  una a vos mismo, y la respuesta de un GM llega firmada por el staff.

- **Las noticias del clan avisan de la elección** cuando hay una abierta, como en el original.

- **Las elecciones del clan, sus votos y las propuestas de paz** ya no se borran al reiniciar el servidor.

- **Aceptar o echar del clan a alguien que no está conectado** le cambia el clan a él también, como en el original. Antes
  entraba después sin su clan, o con el de un clan que ya lo había echado.

### Chat, mapa y pantalla

- **La pantalla de ingreso es nueva**: fondo y logo de CoverAO, las novedades al costado para enterarte de cada
  actualización antes de entrar, cuántos están conectados y la música del inicio, con su volumen a mano.

- **El nombre del personaje admite números**, siempre que empiece con una letra: "Ayrton09" vale.

- **En el ingreso suena sólo su música**: la del mapa arranca al entrar al mundo.

- **La música y los efectos vienen al 20 %.**

- **"Recordarme" en el ingreso**: el juego para escritorio guarda la cuenta y la contraseña de cada server, cifradas, y la
  próxima vez el ingreso ya viene completo; en el navegador recuerda la cuenta.

- **Opciones también desde el ingreso** (el ⚙ de abajo), y con la música del inicio. En el juego para escritorio, el ingreso
  tiene "← Volver" y "Salir", y Opciones suma la pantalla completa, "Volver al menú" y "Salir del juego".

- **Apagar la música la apaga**: al entrar al mundo podían quedar dos temas sonando y el botón cortaba uno solo.

- **La tabla de posiciones se abre encima del ingreso**, sin cortar la música del inicio: se cierra con la ×, con Esc
  o con "entrar al juego".

- **El juego para escritorio abre con un menú**: Jugar, Opciones y Salir, en pantalla completa y con la música del inicio
  sonando hasta que entrás. Jugar muestra tus servers con el último elegido: los agregás por su dirección o IP, con el nombre
  que quieras, y ves cuáles están en línea, cuántos juegan, el ping y su tabla de posiciones. Opciones tiene las mismas del
  juego (audio, video, juego y controles) y valen para todos los servers. Desde el juego, Ctrl+Shift+S vuelve al menú.

- **Los errores y las sugerencias se reportan en GitHub**, como dice el cartel de bienvenida:
  github.com/Ayrton09/CoverAO/issues. El /GM queda para las dudas sobre el servidor donde jugás.

- **Crear la cuenta y el personaje avisa como el original**: cada error dice qué pasó, y si el nombre no vale o ya
  existe seguís en la misma pantalla para corregirlo. Una cuenta que no existe contesta como una contraseña mal
  puesta, para que nadie pueda averiguar qué cuentas hay.

- **El juego anda más liviano**, y **no llueve bajo techo ni en las cuevas**: la lluvia se corta en las cuevas y se desvanece
  al entrar bajo techo. El que hostea puede volver a lo del original, que llueve en todos lados (`LluviaBajoTecho=1`).

- **El tope de FPS llega a lo que elegís**: en 240 ya no se queda en 180.

- **Al apuntar un hechizo se ve hasta dónde llega**: un borde marca ocho baldosas a los costados y seis arriba y abajo.
  El que hostea lo apaga con `AlcanceDelHechizo=0` en el Server.ini.

- **Repartir habilidades es más rápido**: mantené apretado el + o el -. Y las barras de desplazamiento de los paneles
  tienen los colores del juego.

- **La cabeza apoya en la ropa.** Con muchas ropas quedaba un hueco en el cuello, sobre todo de frente: ahora la
  cabeza baja lo justo para tocarla.

- **Los portales dicen a dónde llevan**: cada uno tiene un cartel con su destino, y al clickearlo dice "Teleport a
  Nix". El que hostea lo apaga con `DestinoDeLosPortales=0`.

- **Los jefes muestran su vida**: con un jefe cerca aparece arriba de la pantalla una barra con su nombre y su vida.
  Son jefes los dragones grandes, los gólems, los yetis y las otras criaturas de 50.000 de vida o más; el que hostea
  elige desde cuánta vida con `VidaMinimaDeJefe`.

- **Los amigos, como en el original**: el mensaje a tus amigos también te llega a vos, y quitar a alguien de la
  lista te saca de la suya, aunque no esté conectado.

### Para GMs y para el que hostea

- **GMs**: /TELEP, /IRA, /SUM, /ACC e /INVISIBLE como en el original; pausar frena sólo a las criaturas; en el
  cliente web, Shift+clic en el mapa te lleva a esa baldosa. Las denuncias les llegan como en el original.

- **Más comandos de GM como en el original**: /HORA se anuncia a todo el servidor, /RMATA mata a la criatura
  clickeada y la hace reaparecer, /MIEMBROSCLAN lista un miembro por línea y /BANCLAN le anota la pena a cada
  miembro.

- **Lo nuevo se ajusta en el Server.ini**: `GuardiasAtacan` y sus claves, `NavegacionParaCruzar`,
  `[NIVELMINIMO]`, `MinutosDeFogata`, `MetamorfosisDelDruida`, `AtacarAliadoVuelveCriminal` y `EventoAlRematar`.
  Con 0 (o la tabla de cuevas vacía) cada una vuelve a ser como el original.

- **A quién le vende el mercader se elige en el Server.ini**, por zona y por facción: `ComercioEnRinkel`,
  `ComercioEnLindos`, `ComercioEnCiudadesViejas` y `ComercioEnElResto`. Vienen como el original, y los bots compran
  donde les venden.

- **Las tasas `Exp` y `Oro` multiplican directo** (1 es lo normal), y el panel las muestra aparte de los eventos.
  Como en el original, el evento de experiencia no multiplica lo que se cobra al matar a la criatura (todo lo del
  hechizo que la mata); con `EventoAlRematar=1` en el Server.ini, sí.

- **El mundo no se frena al leer o guardar personajes**: la base trabaja aparte, de a uno y en orden. Un baneo desde
  el panel, un /MOD o una transferencia a alguien que justo está entrando ya no se pierden.

- **Los personajes y las cuentas se guardan en una base**: un archivo, `data/coverao.db`, y nada que instalar. Los
  clanes, el correo, el suelo y las llaves vendidas van también ahí, y cada cuenta anota su último ingreso y desde qué
  IP, como el original. Se elige con `[BASEDEDATOS] Tipo=` en el Server.ini.

- **Una instalación que tenía los personajes en archivos los importa sola** en el primer arranque, verificando cada
  uno, y deja lo viejo al lado. Los `.chr` y `.cnt` ya no son un lugar donde guardar: `Tipo=archivos` no arranca y dice
  qué hacer. `CoverAO.Server importar <carpeta>` hace lo mismo con cualquier carpeta de datos,
  también la de un servidor del original con su correo; `exportar` saca todo a `.chr` y `.cnt`.

- **Para un servidor con páginas web, Postgres**: `[BASEDEDATOS] Tipo=postgres` y dónde está la base, con las mismas
  tablas que SQLite. Con la base vacía, el primer arranque importa la `coverao.db`, o se la pasa antes con
  `CoverAO.Server pasar-a-postgres`. El backup lo hace el servidor mismo, sin `pg_dump`. Con Docker, la base va en su
  propio contenedor: `docker-compose.postgres.yml`, encima del de siempre.

- **El `docker-compose.yml` arranca con la experiencia y el oro normales**: traía x100 de cuando las tasas eran un
  porcentaje.

- **Si la base se cae, el juego sigue**: lo que se guarda espera y se reintenta solo, el panel muestra el estado de la
  base, y el que entra mientras tanto recibe un cartel en vez de quedarse esperando. Si se apaga con la base caída, lo
  pendiente queda en un archivo de rescate que el próximo arranque aplica. `CoverAO.Server restaurar` vuelve a un backup.
  Las IPs baneadas también van en la base, y el importador trae las del original.

- **La base es de un servidor a la vez**: un segundo servidor sobre la misma base no arranca, y los comandos de la
  base no la tocan con el servidor andando. Pasar a Postgres o restaurar un backup la lleva entera, con las fechas y
  los personajes borrados, y no le aplica encima un rescate viejo. Una cuenta de más de 20 letras (la 1.0.0 las
  dejaba crear y ya no podían entrar) no frena la actualización: queda anotada en el informe.

- **Una web puede leer la base de Postgres** con un usuario que sólo ve lo público: personajes, tabla de posiciones,
  clanes, conectados y el catálogo del juego con sus nombres, sin nada de las cuentas y sin el staff.
  `CoverAO.Server crear-usuario-web` lo crea.

- **Bots que juegan solos**, apagados de fábrica: se prenden con `Bots=` y la cantidad. Se van del mapa de los
  guardias del otro bando, y para cazar o trabajar no cruzan los mapas inseguros donde los matan ni van a donde nace
  algo que los mata de un golpe; y a ningún lado cruzan donde nace algo que los mata de dos. No se quedan peleando
  con lo que no pueden lastimar, y en un mapa inseguro tampoco aguantando los golpes de lo que no les conviene
  pelear: se alejan, y si los sigue, se van de ahí por la salida más cercana (y si esa no los deja dar un paso, por
  otra). Persiguiendo una presa no se meten a la vista de lo que los mata. Si sus hechizos no salen siguen con el
  arma, y de muertos van al sacerdote aunque esté en otro mapa. Dos niveles antes de dejar de ser novatos se compran
  pociones propias (antes que nada), ropa, un arma y provisiones para el camino, aunque el herrero les quede lejos,
  si pueden llegar sin que los maten; y el último nivel de novato no lo pasan adentro del dungeon, ni entre los
  guardias que los van a atacar al dejar de serlo, ni donde ya no van a tener cómo volver a comprar. Ponen su hogar en
  una ciudad donde les venden, y si se quedan sin pociones, comida o bebida lejos de toda tienda, caminan hasta un
  mapa seguro (aunque quede lejos) y vuelven a casa con la runa, en vez de cruzar el desierto; y si no encuentran
  dónde cazar, también. Salen a comprar pociones sólo si les alcanza para una. De un lugar lleno salen sin frenar en
  el camino, y el que viaja a otro mapa para trabajar se queda un rato. Desde el último nivel de novato eligen dónde
  cazar por lo que rinde el mapa entero, hasta cuatro mapas más allá, y el Cazador pelea con el arco. No van a cazar
  donde después no tienen cómo volver a comprar, y en el pueblo compran de una el equipo que los mejora. Si pasan unos
  minutos sin sacarle nada a un lugar se van a otro, y si no tienen por dónde salir, vuelven a casa con la runa. Si
  tienen que irse dos veces huyendo del mismo lugar, no vuelven a cazar ahí hasta subir de nivel; lo que les pega en el
  camino también los hace huir, y sin dónde cazar en un mapa inseguro caminan hasta uno seguro. De camino no se quedan
  a cazar donde no elegirían cazar, y acorralados, los que saben magia se defienden con hechizos. Si salen a comprar
  sólo por un gusto (equipo mejor, un pergamino) y vuelven sin nada, esperan un buen rato antes de volver a intentarlo.
  Al pueblo entran por donde se llega a la tienda, y no por la orilla de afuera de la muralla, y encuentran caminos que
  antes no veían: de los Campos Abiertos a Rinkel por el Río Otoren, sin cruzar el desierto. Si alguien se les para en el
  camino, lo rodean o esperan a que se corra en vez de abandonar el viaje, y si es una criatura que pueden matar, la
  matan y siguen. Por lo que vienen pegando saben de antemano a qué criatura no le van a sacar nada, y no la salen a
  cazar; y lo que les pega y matan rápido (el Lobo, desde cierto nivel) se lo sacan de encima aunque no sea lo que salen a
  buscar. Huyendo corren, y si algo que los mata de dos golpes se les acerca dejan la pelea o el viaje; lo que se acerca
  tampoco los encuentra quietos. Una racha de golpes errados ya no les hace dar una criatura por imposible, y antes de
  pelear se ponen el arma aunque vengan de trabajar con la herramienta en la mano. Si tienen que irse de un mapa
  huyendo, no se meten en un rincón del de al lado que no tiene otra salida que volver.
  Con la vida en rojo, lo que les pega en un mapa seguro también los hace huir, y el que queda varado donde no le
  venden sale a pie a buscar el pueblo más cercano que le vende lo que le falta, sin cruzar los mapas donde los
  guardias van por él.
  Ya no compran comida o bebida para revenderla en el mismo mostrador, y si la runa los deja donde les venden, compran
  ahí. Acorralados por algo que los persigue pelean sólo si la pelea se gana; si no, se van del mapa. El rescate del
  varado sigue si se corta en el camino, y al ir a un pueblo entran por el pueblo y no por un rincón de afuera de la
  muralla.
  Si la puerta por la que iban a salir está tapada, salen por la de al lado, y de un lugar como Lindos, desde el que no se
  caza caminando a ningún otro lado, se van con la runa apenas compran o cuando dejan de ganar experiencia.
  Con la mochila llena tiran lo que no vale nada ni les sirve, como los anillos y las plumas del botín, para que entre el
  arma o la ropa que van a comprar.
  Si a cuatro mapas o menos hay un lugar de caza donde las criaturas suman el doble de experiencia que en el mejor que
  tienen sin cruzar peligro, lo cruzan para ir, y por el camino cazan lo que rinda parecido.
  Desnudos, sin la ropa de novato, van por ropa antes que por pociones, y si no hay sastre al que lleguen sin peligro,
  vuelven con la runa o a pie, como cuando les falta comida; y en las pociones no se gastan lo de la ropa.
  Pasado el novato se mudan a un lugar de caza que sume una vez y media lo del suyo, no el doble.
  Un lugar de caza que dejan porque no les da nada no lo vuelven a elegir por quince minutos, en vez de cinco.
  Camino a un lugar de caza frenan por lo que aparece sólo si tienen ganas de pelear, y entonces lo cazan; trabados por
  una criatura a media vida se toman la poción, y si no llegan al sacerdote para curarse el veneno usan la runa.
  Salen a comprar pociones cuando les quedan menos de cien, no apenas toman una.
  No compran el pergamino de un hechizo que no pueden lanzar, como el de doscientas mil que pide mil de energía.
  Con mucho oro no caminan al pueblo sólo para vender unas monedas de botín, y para fabricar lejos juntan material para una
  tanda entera antes de ir.

## 1.0.0 (2026-09-24)
La mayor parte sale de cruzar el servidor contra el original sistema por sistema; el resto son pedidos del tester
y lo que quedó sin contar desde el 4 de septiembre.

### Facciones y mundo

- **Ya te podés enlistar.** Jerek te enlista en la Armada Real, Barinke Fauster en la Milicia y el Demonio en la
  Legión del Caos; si ya sos de su bando, te dan la recompensa. Demedor Falentus y Halinte Ganre le dan la
  ciudadanía al renegado.

- **Los guardias de las ciudades atacan** a las facciones enemigas de su bando, te persiguen hasta que salís de
  la ciudad y después vuelven a su puesto. A los newbies (hasta nivel 15) no los tocan.

- **Los pasajes que cruzan el agua piden 80 de Navegación.** Entre puertos del mismo continente, nada.

- **Las cuevas piden nivel**: la Cueva orca 20, el Veriil 28, el Dragón 30, el Zero 35 y el Cristal 40, entre
  otras.

- **Desconectarse no es escapar.** En un mapa inseguro tu personaje se queda los cinco segundos de la cuenta de
  salida, y si te atacan la cuenta vuelve a empezar.

### Combate y magia

- **La magia pega con otra cuenta**: depende del nivel, de la clase, de los objetos mágicos y de la resistencia
  del que la recibe. Es un cambio de balance a propósito, tomado de aoweb.

- **El hechizo cae sobre lo que clickeaste**: si hay una criatura y un jugador, gana la criatura. Sin blanco ya
  no te cae encima, y curarle el veneno a alguien sano no te cobra el maná.

- **Atacar a una criatura con hechizos o flechas pide el modo combate.** La flecha que no pega no se gasta.

- **Lanzar un hechizo ya no te saca del ocultamiento.** Honor del Paladín sube además agilidad y fuerza, y la
  Tormenta ácida envenena.

- **La invisibilidad, como en el original**: te ves latiendo, se puede volver a lanzar, avisa al terminarse y
  al invisible ya no se lo atraviesa.

- **Inmovilizar no es paralizar**: la criatura no camina pero sigue pegando, y el jugador inmovilizado puede
  usar /SALIR. El fuego fatuo también inmoviliza.

- **La metamorfosis del druida ya no se vence**: dura hasta que morís o salís del juego.

- **Resucitar lleva un par de segundos**, con su sonido y su brillo, y el hechizo te deja con la comida y la
  bebida llenas.

- **La gracia al entrar se corta apenas hacés algo**, caminar incluido.

- **Más sonidos en la pelea**: el arco al acertar y al errar, y el golpe a otro jugador, que además deja sangre.

### Criaturas y mascotas

- **Las criaturas giran hacia lo que atacan**, las magas tiran el hechizo mientras se acercan, y la parálisis
  les dura lo que en el original.

- **La que te perseguía te suelta** cuando salís del mapa, te morís o te desconectás.

- **Reaparecen en cualquier punto del mapa, lejos de los jugadores**, salvo las que tienen un lugar fijo.

- **Lo que mata tu mascota lo cobrás vos**: la experiencia, el oro y lo que suelta. Y tu mascota, tu familiar y
  lo que invocás nunca aparecen adentro de una pared.

### Objetos y oficios

- **El trabajo arranca con un clic**, igual que con el doble clic. Cambiar de herramienta o /SALIR lo cortan.

- **Las pociones de fuerza y agilidad duran lo que en el original**: media hora las comunes, hora y media las de
  Alquimia. Los atributos no pasan de 35.

- **El pendiente del sacrificio te salva el inventario al morir**, gastando una de sus tres cargas.

- **La ropa de mujer es sólo para personajes mujer**, y cada montura pide el nivel, la clase y la raza de su
  ficha: el huargo, sólo orcos.

- **Reglas del original que faltaban**: con el arco no se pega cuerpo a cuerpo, los objetos piden su nivel
  (la barca también), en la arena no se roba y desnudo no se recupera energía.

- **Las botellas se llenan en el agua** y se toman.

- **La fogata se ve como fogata** y se apaga sola a los cinco minutos.

### Comercio, banco y hogar

- **El mercader, como en el original**: vende lo del original, se repone solo, y la llave de una casa se vende
  una sola vez. Si otro compra en la misma tienda, lo ves al momento.

- **El banco, como en el original**: el doble clic al banquero abre el panel del oro, con la bóveda a un botón
  (o con /BOVEDA).

- **El hogar se pide al sacerdote** de la ciudad donde estás, desde Acciones o con /HOGAR.

### Chat, mapa y pantalla

- **El mapa del mundo**: doble clic en el objeto Mapa. Muestra dónde estás, y por zona, sus criaturas y sus
  cuevas.

- **Gritar y el global**: empezá el mensaje con `-` para todo el mapa o con `;` para todo el servidor. El chat
  del clan sale sobre la cabeza.

- **Los teletransportes se ven de los dos lados**, y lo tirado en el piso se ve al volver a un mapa.

- **Al fantasma se lo puede pisar**: pasa a la baldosa de la que venís.

- **Los carteles del ingreso son los del original.** La contraseña nueva pide seis caracteres, y el código de
  recuperación es un PIN de cuatro números.

- **El juego anda más liviano**, y en Opciones, Juego, podés ocultar la lluvia bajo techo.

### Para GMs y para el que hostea

- **GMs**: /TELEP, /IRA, /SUM, /ACC e /INVISIBLE como en el original; pausar frena sólo a las criaturas; en el
  cliente web, Shift+clic en el mapa te lleva a esa baldosa.

- **Lo nuevo se ajusta en el Server.ini**: `GuardiasAtacan` y sus claves, `NavegacionParaCruzar`,
  `[NIVELMINIMO]`, `MinutosDeFogata` y `MetamorfosisDelDruida`. Con 0 (o la tabla de cuevas vacía) cada una
  vuelve a ser como el original.

- **Las tasas `Exp` y `Oro` multiplican directo** (1 es lo normal), y el panel las muestra aparte de los eventos.

- **El anticheat tiene memoria**: a las tres trampas se echa y a las seis se banea. Los movimientos grandes de oro
  quedan registrados.

- **Bots que juegan solos**, apagados de fábrica: se prenden con `Bots=` y la cantidad.


## 1.0.0 (2026-09-16)
Casi toda esta tanda sale del informe del tester del 14 de septiembre, más dos cosas que aparecieron
midiendo el combate contra el servidor original.

- **Las criaturas te llaman por su nombre.** Cuando un bicho te lastimaba con un hechizo, el mensaje te
  decía su número de ficha: «598 te ha quitado 65 puntos de vida». Ahora dice «Fuego fatuo».

- **La ventana de habilidades muestra lo que tenés.** Se abría con todo en cero apenas te conectabas, y
  después se quedaba con los valores viejos aunque el chat te avisara que habías subido una. Y los puntos
  libres seguían figurando como disponibles después de repartirlos.

- **La puerta cerrada frena.** Cerrabas una puerta y se podía cruzar igual: el servidor la trababa, pero tu
  pantalla te dejaba pasar y después te devolvía de un tirón.

- **Las criaturas reaccionan como en el original.** Pensaban una vez por segundo, cuando el juego original
  las hace pensar dos veces y media más seguido. Se notaba en que tardaban en verte, en que no podían
  perseguirte (se movían una baldosa por segundo contra las casi cinco tuyas) y en que pegaban más
  espaciado de lo que les corresponde.

- **Los bichos grandes tardan en volver.** Reaparecían todos a los cinco segundos, del más chico al más
  grande. Ahora los comunes tardan medio minuto, los que dan mucha experiencia cinco minutos, y los cuatro
  jefes del mundo media hora. El que hostea puede cambiar los tres números.

- **Pegar con la habilidad todavía verde rinde más.** El poder de ataque subía a los saltos: pasar de
  treinta a treinta y uno en una habilidad te daba de golpe lo que antes no te daba nada. Ahora sube
  parejo, igual que la evasión, que siempre lo hizo así.


## 1.0.0 (2026-09-04)
Esta tanda es de **juego**: cosas que se sienten peleando, comerciando o entrando al mundo. Varias las
encontró el tester jugando, y otras salieron de cruzar el servidor contra el original línea por línea.

- **Morir se escucha.** El original hace sonar un grito cuando un personaje cae, y acá no sonaba nada: te
  morías en silencio, y el que te mataba tampoco escuchaba nada.

- **Comer y fabricar también.** Morder una manzana, comer cualquier cosa, el martillo del herrero y el laburo
  del carpintero tenían su sonido en el juego original y acá faltaban los archivos, así que el servidor los
  pedía y no sonaba nada.

- **Las bolsas de oro se abren.** Los sacos de oro daban su valor en monedas en el original y acá contestaban
  "No puedes usar ese objeto".

- **El fuego dejó de ser una condena.** Que te incineraran duraba dieciséis minutos y te sacaba unos dos mil
  setecientos de vida: no se sobrevivía. En el juego original dura dos segundos y te pega dos veces. Y
  mientras te estás quemando no podés pegar, que también es del original.

- **Pelear cuerpo a cuerpo hace ruido.** El golpe que entra y el que falla suenan; hasta ahora, salvo el
  quejido de algunas criaturas, pegar era mudo.

- **Cinco segundos de gracia al entrar.** Las criaturas no te eligen de blanco cuando acabás de conectarte ni
  cuando un GM te teletransporta. Antes, aparecer en medio de un nido era comerte el primer golpe antes de
  que la pantalla terminara de dibujarse. Si vos atacás primero, te devuelven el golpe igual.

- **La montura ya no se pierde al salir y volver.** Aparecías a pie pero el inventario decía que estabas
  montado, y de ahí en más el caballo funcionaba al revés: se veía normal cuando estabas arriba y montado
  cuando te bajabas. Ahora desconectarte te baja del caballo, como en el original.

- **Si morís navegando quedás hecho un barco fantasma** y podés seguir remando. Al llegar a la costa te bajás
  y sos un fantasma común. Antes quedabas hecho un montón de huesos arriba del agua.

- **La criatura que estás peleando es tuya por un rato.** Te persigue a vos aunque haya alguien más cerca, así
  que el que llega después no te la roba parándose en el medio. La marca dura mientras la sigas golpeando.

- **El mercader dice la verdad.** La vitrina mostraba el stock de antes de comprar, algunos precios salían de
  la ranura y no del objeto, y a los mercaderes que nunca se quedan sin nada (el alquimista, el herrero) se
  les agotaba la mercadería.

- **Fabricar de más se rechaza en vez de recortarse.** Pedir cien flechas con material para diez te daba diez
  sin decir nada; ahora te avisa, como en el original. Y la herrería no tiene tope de cantidad.

- **Los comandos de administración aceptan nombres de dos palabras** (escribiéndolos con un `+` en el medio,
  como en el original) y la palabra `YO` para referirte a vos mismo.

- **La alineación del clan se mostraba mal**: las cuatro salían cambiadas.


## 1.0.0 (2026-08-28)
Esta tanda es casi toda **dibujo**: se cruzó el cliente entero contra el motor del juego original y se
corrigió todo lo que no coincidía. Son unos setenta y cinco arreglos; lo que más se nota:

- **El mundo se mueve a la velocidad de siempre.** Todo lo animado (la caminata, el oleaje, las antorchas, la
  lava, las cataratas) iba al doble de rápido, y algunas baldosas hasta seis veces. Por eso el muñeco parecía
  patinar contra el piso al caminar.

- **Los efectos de los hechizos caen donde tienen que caer.** Salían hasta tres baldosas y media más abajo:
  el destello con el que aparecés al entrar quedaba hundido en los pies en vez de envolverte. Y los hechizos
  de área ahora muestran su animación de verdad, no un cuadrado de color.

- **La noche es gris, no azul**, y el amanecer y el atardecer tienen los colores del original. Las luces de
  adentro de las casas ya no atraviesan el techo: de noche los techos de las ciudades se veían llenos de
  cuadrados brillantes.

- **Estando muerto el mundo se apaga.** Todo se ve a un cuarto de su brillo mientras sos fantasma, y ninguna
  luz te ilumina. Además el fantasma aparece y desaparece, en vez de quedarse como un dibujo fijo, y camina
  más rápido que un vivo.

- **Al que se oculta lo seguís viendo como una silueta que va y viene.** Ocultarse nunca te borró de la
  pantalla de los demás en el juego original; esto cambia bastante el enfrentamiento entre jugadores.

- **Las puertas, los estandartes y las antorchas de pie tapan al que está detrás.** Antes el personaje (y su
  nombre) quedaban flotando por delante del frente de la casa. Lo mismo con los objetos tirados en el piso.

- **El equipo de tope tiene su resplandor.** Quince objetos del juego traen aura y no se dibujaba ninguna.

- **El clan aparece sobre la cabeza**, debajo del nombre, que es con lo que se reconoce a un aliado antes de
  que empiece la pelea.

- **Lo que decís se parte en renglones y dura más**, y el color cambia según cómo hables: susurro, grito,
  global. Los números de daño ahora acompañan al personaje mientras se mueve en vez de quedarse clavados.

- **El agua es una pared.** Contra la orilla el personaje se metía medio paso en el agua y rebotaba varias
  veces por segundo, con toda la pantalla temblando. Y **paralizado ahora girás pero no caminás**: antes el
  muñeco recorría el mapa mientras para el resto seguías quieto donde te paralizaron.

- **El cartel del lugar es el dibujo pintado del original**, y ya no aparece en los 139 mapas que no tienen
  ninguno.

- **Se sacaron cosas que el juego original no hace**: el salto y el arco blanco al pegar, el halo de los
  objetos tirados, el velo azul de la lluvia y el símbolo sobre la cabeza al trabajar.

- **Lo que se te cae de una criatura ya no aparece dentro de una pared** ni sobre un teleport: busca una
  baldosa donde se pueda juntar, y si ahí ya hay algo igual, se apila.

- **Meditar entrena la habilidad Meditar**, cada vez que recuperás maná. Cuanto más alta, más seguido
  recuperás.

- **Los hipocampos se pescan en mar abierto.** Salí al océano con la **red de pesca** y ahí sacás Hipocampo
  en vez de los cuatro peces de siempre. La caña no cambia: sigue dando Pargo en cualquier agua. (En el juego
  original el hipocampo existía en los datos pero no había forma de conseguirlo; quien hostea puede volver a
  ese comportamiento con `HipocamposEnMarAbierto=0`.)

- **El que se desconecta desaparece de golpe.** Se quedaba dos segundos y medio desvaneciéndose en la
  pantalla de los demás.

- **Ya no te quedás caminando solo.** Si movías un objeto del inventario mientras caminabas y soltabas la
  flecha, el personaje seguía de largo hasta que volvieras a apretar y soltar esa misma tecla. Pasaba lo mismo
  con los carteles de confirmación, y con el macro: el golpe quedaba repitiéndose.

- **El teleport que planta un GM se ve.** Gira y alumbra, como en el juego original; antes quedaba invisible.

- **La fogata prendida arde.** Antes era idéntica a las ramitas apagadas (el mismo montón de leña) y sólo la
  prendida sirve para descansar, así que no había forma de saber si te había salido. Ahora se ve el fuego.

- **Podés ver quién está jugando sin entrar.** Hay una página con los conectados y una tabla de posiciones, y
  se llega desde la pantalla de ingreso. Antes, para saber si había alguien adentro había que entrar. Los
  administradores no figuran en la tabla, y no se publica dónde está parado nadie.

- **`/eventos` contesta.** El comando y el botón "¿Hay eventos?" existían y no decían nada, ni siquiera cuando
  un administrador tenía puesta experiencia, oro o botín multiplicados. Ahora dicen qué está corriendo.

- **Lo que se va del inventario se desequipa.** Mandar por correo un anillo o un pendiente que tenías puesto
  se llevaba el objeto y te dejaba su bonus, para siempre y acumulable. Ahora se te saca al irse, como cuando
  lo tirás o lo vendés.

- **Los hechizos de área respetan dónde y a quién.** Eran el único ataque del juego que no preguntaba si se
  podía: con una Bomba mágica se le pegaba a un compañero de clan, al cónyuge, a alguien de tu propia facción
  y en las ciudades, donde el PvP está prohibido. Ahora pasan por el mismo control que el resto.

- **El mercader cobra por lo que vende.** Cuando se le agotaba un producto, la ranura se quedaba con el
  precio del anterior, así que el siguiente objeto que entrara ahí se compraba y se vendía a un precio que no
  era el suyo. Ahora el precio sale siempre del objeto, como en el juego original.

- **Montar pide saber montar.** Cualquiera se subía a una montura con la habilidad de Equitación en cero, y
  arriba del animal se pega más fuerte. Ahora cada montura exige los puntos que pide en el juego original (de
  25 a 65 según cuál sea), igual que los barcos piden Navegación.

- **Meditar no aguanta que te peguen.** La meditación seguía dándote maná mientras te estaban golpeando. Ahora
  un jugador te la corta de un golpe y una criatura también, si el golpe es lo bastante fuerte para tu
  Inteligencia y tu Meditar. Y al que medita le cuesta más esquivar, como allá.

- **El barco no se tira ni se rompe estando arriba.** Soltarlo en medio del mar te dejaba caminando sobre el
  agua para siempre, sin barco con el que volver a la costa. Lo mismo con la montura: tirarla te baja del
  animal antes de que se vaya al piso.

- **Con la tienda o la bóveda abierta no se toca el piso.** Tirar, levantar y destruir objetos con una ventana
  de comercio abierta quedaban fuera de la vista del comerciante, y el doble clic abría una segunda ventana
  encima de la primera.

- **El líder no puede abandonar su propio clan.** Si lo hacía, el clan quedaba sin nadie que pudiera aceptar,
  echar, declarar la guerra o firmar la paz, y no había forma de arreglarlo desde adentro del juego.

- **El servidor deja constancia de los intentos de trampa.** No había ninguno registrado: donde el juego
  original anota y corta, acá se recortaba el pedido en silencio y el que hostea no se enteraba nunca. Ahora
  quedan en el registro del servidor y se ven en el panel.

- **Repartir más puntos de habilidad de los que tenés corta la conexión**, y no aplica ninguno: es lo que
  hace el original. El panel de Habilidades del cliente ahora no te deja pasarte, y te muestra cuántos te
  quedan mientras repartís.

- **Correr más rápido de lo que el juego permite te saca.** El control que había miraba paso por paso; le
  faltaba el del juego original, que mira el promedio sostenido y avisa a los administradores conectados. La
  primera vez no echa a nadie: hace falta repetirlo.

- **Comprar una cantidad imposible de un producto te banea.** Es el único baneo automático que tiene el juego
  original, y se anuncia a todo el servidor.

- **El servidor puede exigir la versión del cliente.** Los cinco paquetes de ingreso siempre trajeron la
  versión y no la miraba nadie; ahora el que hostea puede pedir una y al que llega con otra le sale el cartel
  de *juego desactualizado*. Viene apagado: se enciende escribiendo la versión en el `Server.ini`.

- **Estando muerto, tirar y destruir no te contestan.** Los dos avisaban "estás muerto" donde el juego
  original no dice nada. Es un detalle chico, pero de los que se notan: el cartel salía por cosas que allá
  pasan en silencio.

- **La montura que estás usando no se vende.** Se la podías vender al mercader estando arriba: te bajaba del
  animal y se la llevaba igual. El juego original no te deja y te lo dice.

- **El arco tiene su cadencia.** Se podía disparar tan rápido como el cliente mandara los clics: el camino del
  disparo no tenía ninguna espera. Ahora respeta el intervalo del juego original, y como allá, recién disparado
  tampoco se puede pegar ni tirar un hechizo.

- **Para el que hostea: un solo puerto.** El juego entra por la misma dirección que sirve la página, así que
  en el router se abre uno en vez de dos. Antes, con uno solo, tus amigos veían la pantalla de ingreso y no
  podían conectarse nunca. Y con dominio propio, el HTTPS pasa a ser una sola regla del proxy.

- **Macro: mantené la tecla apretada y la acción se repite.** Sostener **Ctrl** sigue golpeando y sostener
  una **F1–F10** sigue usando lo que tengas atado, a la velocidad del cliente original. Viene puesto; si
  preferís apretar una vez por golpe, se apaga en Opciones → Juego. Los oficios (minar, talar, pescar,
  fundir) siguen repitiéndose solos como siempre, prendas o no el macro.

- **Las metamorfosis del druida funcionan.** Los once hechizos (Murciélago, Lobo, Jabalí, Tigre, Oso Pardo,
  Tortuga, Araña, Demonio, Árbol, Gólem y Dragón) transforman al druida en la criatura, con los bonos al
  golpe y a la defensa que dice cada hechizo. **Y las criaturas más débiles que tu forma no te atacan**: con
  el murciélago te dejan de molestar las ratas, con el dragón te ignora todo salvo los doce bichos de tope.
  Por eso el Árbol vale aunque casi no pegue: es para pasar desapercibido. Dura **dos minutos**; morir o
  desconectarse la corta, y no se puede lanzar montado ni arriba de una barca. (En el juego original esos
  pergaminos se vendían hasta por 2.200.000 de oro y lanzarlos no hacía nada. Quien hostea cambia la duración
  con `MetamorfosisDelDruida`.)

- **Drop global: cualquier criatura puede soltar un accesorio de los buenos.** Es raro de verdad (del orden
  de uno por personaje en todo el camino hasta nivel 40), así que sigue siendo un hallazgo y no una fuente;
  quien hostea lo cambia con `DropGlobal`. La lista de los veintiséis objetos y qué tan raro es cada uno son
  las del juego original, que traía la tabla hecha y nunca la usó.


## 1.0.0 (2026-08-01)
- **Cada raza usa la ropa que le corresponde.** El elfo, el humano, el drow y el orco son razas altas y visten
  igual; el enano y el gnomo son bajos y tienen su propia ropa. Antes el elfo y el gnomo estaban cambiados: al
  elfo sólo le entraba ropa de bajos.

- **Pasá el mouse por un objeto y te dice todo.** Qué es, cuánta defensa o daño da, qué nivel pide (y si
  todavía no lo alcanzás) y a qué clases y razas les está prohibido. También en la tienda, así te enterás
  ANTES de comprarlo.

- **Las ventanas del comercio y del banco son más anchas.** Entran cuatro objetos por fila en vez de dos, así
  se ve el stock del mercader y tu inventario de una sola mirada, sin tanto scroll.

- **Tres habilidades que no subían nunca ahora suben usándolas.** **Tácticas** la entrena el que RECIBE los
  golpes de una criatura (acierte o falle el bicho), que es como se sube la evasión; **Supervivencia** ahora
  también sube al hacer fogatas, no sólo al encenderlas; y **Domar** sube cada vez que domás una criatura.
  (Recordá que con hambre o sed en cero no sube ninguna habilidad, y viajar en barco te deja las dos en cero.)

- **Las criaturas pegan a su ritmo.** Cada una vuelve a atacar recién cuando le toca, como en el original;
  antes te pegaban mucho más seguido, así que el mundo era bastante más duro de lo que debía. También suena
  el golpe que entra, se ve la sangre, y el que te erra te lo muestra.

- **Los pases del pirata de Rinkel.** Te los vende y después no te los acepta: su ficha dice que salen de la
  ciudad y él está en el puerto. Es un error de los datos del juego original, así que por fidelidad quedan
  como están; quien hostea puede hacerlos funcionar con `PasesDeRinkel=1`.

- **Los lingotes se hacen solos.** Usá el mineral, hacé clic en la fragua y el personaje sigue fundiendo sin
  que le toques nada más, igual que al minar o al pescar. Y cuánta Minería hace falta depende de tu oficio: el
  **minero** funde con el mínimo del mineral (hierro 30, plata 60, oro 80), el **herrero** necesita la mitad
  más (45 y 90, y el oro no lo puede hacer) y cualquier otra clase el triple. (Quien hostea puede poner un
  guardia anti-macro que te pida una clave mientras trabajás, con `Centinela=1`.)

- **El Carro de Minería cumple lo que promete**: si lo llevás encima, al morir salvás el 70% de cada mineral.

- **Las monedas de oro del piso van directo a tu bolsa.** Antes te ocupaban una ranura del inventario como un
  objeto cualquiera.

- **El "?" del libro de conjuros dice cuánto pega y cuánto cuesta**: el daño o la cura calculados para tu
  nivel, el maná, la energía y la Magia que pide.

- **Tocá a tu familiar y te muestra su ficha**: nivel, vida, golpe y las habilidades que fue aprendiendo.
  (Quien hostea puede además hacer que salga a pelear solo, con `FamiliarBusca=1`.)

- **Volumen de los efectos**, en Opciones, aparte del de la música. Antes sólo se podían apagar del todo.

- **Más avisos cuando el juego te frena**: por qué no podés usar esa ropa, cuánta Minería te falta, o que el
  cartel de "no tenés materiales" a veces significa que te quedaste sin energía.

- **Los Magos, Druidas y Cazadores tienen familiar.** Se elige al crear el personaje y se le pone nombre: el
  Mago puede llevar un Fuego Fatuo, un Elemental, un Ely, un Duende o un Hada; el Druida y el Cazador, bestias
  (Ent, Lobo, Tigre u Oso). Al elegirlo te entra al libro el hechizo **Llamado al familiar**, que no vende
  nadie: lanzalo para sacarlo y lanzalo otra vez para guardarlo. Pelea con vos, gana la misma experiencia que
  vos mientras está afuera, sube de nivel y va aprendiendo habilidades: envenenar, paralizar, desarmar, cegar,
  o tirar hechizos si es de los mágicos. El Ely aprende a **curarte a vos** cuando te ve herido. Si lo matan
  queda muerto y hay que llevarlo a la **Veterinaria**, que también lo cura. Su ficha está en el panel de
  estadísticas.

- **Tus mascotas viajan con vos.** Antes se quedaban tiradas en el mapa anterior cuando cruzabas una salida o
  te teletransportabas. Y el hechizo **Resucitar familiar o mascota** ahora resucita de verdad: antes decía que
  sí y no pasaba nada.

- **Las criaturas hacen ruido.** Rugen cuando te atacan, se quejan cuando les pegás y gritan al morir. El
  combate contra bichos era completamente mudo. También suena el escudo cuando alcanzás a bloquear un golpe, y
  el hechizo *Resucitar* volvió a su sonido clásico.

- **Lo que se te cae al morir sigue ahí aunque el servidor se reinicie.** Antes, cada reinicio limpiaba el
  suelo y te quedabas sin la mochila. (Quien hostea puede apagarlo con `PersistirSuelo=0`.)

- **El juego te explica los rechazos que confunden.** Cuando el servidor te frena por algo que parece un bug y
  no lo es ("estás muy lejos" del banquero, "primero hacé clic" estando al lado del mercader, no poder tirar el
  equipo de novato) te aparece una línea de contexto abajo, una sola vez por sesión. Y al equipar una
  herramienta te avisa que todavía falta usarla para ponerte a trabajar.

- **Crear personaje pasó a estar dentro de tu cuenta.** La pantalla de inicio ofrece sólo conectarse y crear
  cuenta; al crear la cuenta entrás directo a tu lista de personajes, y el botón de crear ya no te vuelve a
  pedir la cuenta ni la contraseña. Y **borrar un personaje funciona** también con una cuenta recién creada:
  antes se quedaba sin hacer nada.

- **La fragua y el yunque del herrero funcionan.** Para hacer lingotes: usá el mineral que tenés en el
  inventario y hacé clic en la fragua. Para forjar: equipate el martillo y hacé doble clic en el yunque. Fundir
  pide skill de Minería, así que si te rebota es que todavía te falta oficio.
- Darle rango de GM a alguien desde el panel de administración ahora tiene efecto. Antes el panel decía que sí
  y la persona seguía sin poder usar los comandos.
- Ya no se pierde lo que hiciste si otro programa toca la carpeta del servidor mientras jugás: el antivirus,
  una copia de seguridad o una carpeta sincronizada alcanzaban para que un guardado se perdiera en silencio.

- Al crear el personaje se elige bando: Nix te hace del Imperio e Illiandor de la República. Antes la
  pantalla ofrecía doce ciudades que no existen y todos nacían imperiales.
- Los personajes nuevos aparecen en el Dungeon Newbie, con su sacerdote, su tabernero y sus salidas a las
  ciudades, como en el original.
- Se puede cambiar la contraseña de la cuenta, y recuperarla con el código que se elige al crearla. Antes,
  perder la contraseña era perder la cuenta y todos sus personajes.
- El Convertidor cobra las 100.000 monedas de oro que cuesta la ciudadanía. Antes la regalaba.
- El selector de hogar lista las doce ciudades que existen de verdad. Las que ofrecía antes no existen en
  este juego, y elegir una te mandaba a otra.
- Cuando se rompe el récord de jugadores conectados a la vez, el servidor lo anuncia.
- Los administradores ven quién se desconecta, no sólo quién entra.
- `/fundarclan`, `/cerrarclan` y `/divorcio` andan escribiéndolos, además de por su botón.
- Ya se puede reconfigurar cualquier tecla: engranaje ⚙ → Opciones → Configuración de controles.
- Opciones nuevas: volumen de la música, tope de FPS, zoom y escalado del mundo. Todo se guarda.
- El teclado es el del original: C combate, E equipar, R robar, S seguro, A agarrar, T tirar, U usar, D domar.
- Privados con `\Nombre mensaje`, o con doble clic derecho sobre un jugador.
- El juego suena: 178 efectos y 14 pistas de música (la música arranca apagada; se prende con el botón ♪).
- Las estadísticas muestran de verdad tus muertes y tus kills por bando, que antes salían siempre en cero.
- Los guardias, hechiceros y nigromantes llevan puestos su arma, su escudo y su casco: antes salían desarmados.
- Los yacimientos de oro y de plata dan oro y plata. Antes todos daban hierro, picaras donde picaras.
- Los ítems que prometen un bonus en el nombre ahora lo dan: Nudillos (+10), Anillo de Agilidad (+5),
  Botas de Celeridad (+10) y Anillo del Carisma (+10).
- Meditar devuelve maná según tu maná máximo, y la habilidad Meditar por fin sirve: entrenada acierta siete
  veces más seguido.
- Los hechizos que van sobre uno mismo (invisibilidad, las metamorfosis, Aura sagrada, Golpe certero,
  Inspiración, Honor del Paladín) se lanzan solos, sin pedir un objetivo.
- Los sacos de créditos, el de tiempo de donador y el Anillo Dorado ya no se pueden tirar al piso sin querer.
- Los comandos de administración se pueden usar desde el cliente web: /telep, /ci, /carcel, /sum,
  /invisible y 73 más. Se listan con /ayudagm. Antes el cliente contestaba "comando desconocido"
  a todos, así que quien hosteaba no tenía forma de usarlos.
- Si cerrás sesión navegando, volvés en tu barco y no a pie en medio del mar.
- El servidor guarda a todos los conectados al apagarse, aunque se lo cierre desde la ventana.
- El Portal planar abre de verdad: se lo tira sobre una baldosa libre, tarda cinco segundos en aparecer y
  dura diez. Mientras hay uno abierto el juego te dice cuánto falta para poder tirar otro.
- Cuando se conecta alguien de tu lista de amigos te avisa, igual que ya avisaba cuando se iba.
- Dejar tu facción te avisa que la dejaste. Antes te ibas sin que el juego dijera nada.
- Los mapas de newbies no dejan pasar al que ya dejó de serlo, y el que sube de nivel dentro del dungeon de
  newbies sale a la ciudad que le toca por su bando.
- Tirar un arma arrojadiza sin tener ninguna equipada te contesta; antes la tecla no hacía absolutamente nada.
- Un miembro de la Armada Real no puede atacar de una a las criaturas: primero tiene que hacerse renegado.
