**RimWorld 1.7** · [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3828798135) · [English guide](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/README.md) · [Русское руководство](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/README.ru.md)

Agent Bridge connects a running colony to an MCP client or a local script. Start in read-only mode to check supplies and jobs, enable fair play for orders, or use the developer tools on a test map.

### Install

Download **AgentBridge-1.1.12.zip** under Assets and extract it into RimWorld’s `Mods` folder. Enable one copy of Agent Bridge and restart the game. The automatic source archives require a build. Workshop subscribers can use Steam’s update instead.

**Diagnostics** · Errors that arrive together during startup now share a stable count. Masking of credentials and local paths happens before grouping.

### Eight reported command failures

| Command | What changed |
| --- | --- |
| `gizmo`, `target` · #7 #8 | Turrets use their own targeting order, including when a command and target arrive together. |
| `build` · #9 | Reject objects without a construction blueprint before placement. |
| `gizmos`, `gizmo` · #10 #12 | Preserve earlier commands when a provider fails. A failed button is disabled. This covers errors reported with VFE Security and Hospitality. |
| `hediff` · #11 | Reject an unknown body part or a missing implant site before adding the condition. |
| `colony` · #13 | Return a clear error at the main menu. |
| `assign` · #14 | Check policies for every selected pawn before applying them to the group. |

### Since GitHub release 1.1.7

- Compact activity icons, movable in settings. Only active operations and profiling animate. Local TPS recording is optional and off by default.
- Inspect pending operations, grouped errors and short CPU profiles. Save loading reports mod-list mismatches and waits for your decision.
- Multi-reward quests require a choice. The setup wizard leaves unrelated prompts to the player. Requests can require fair play, and live tests require an explicit flag to change a loaded colony.

[Full changelog](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/CHANGELOG.md) · [JSON API](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/docs/PROTOCOL.md)

---

## Русский

Agent Bridge подключает MCP-клиент или скрипт к запущенной RimWorld. В режиме чтения можно проверять запасы, здоровье и работу колонистов. Для приказов есть честный режим, для разработки модов — диагностика и управление тестовой картой.

### Установка

Скачайте **AgentBridge-1.1.12.zip** из раздела Assets и распакуйте в папку `Mods` игры. Включите одну копию мода и перезапустите RimWorld. Автоматические архивы исходников требуют сборки. Если вы подписаны в Мастерской, достаточно обновления через Steam.

**Диагностика** · Одинаковые ошибки, поступившие одновременно при запуске, теперь попадают в одну группу. Секреты и локальные пути скрываются до подсчёта.

### Что исправлено

| Команда | Изменение |
| --- | --- |
| `gizmo`, `target` · #7 #8 | Турель получает штатный приказ наведения, даже если цель указана вместе с нажатием кнопки. |
| `build` · #9 | До размещения проверяется наличие строительного чертежа. |
| `gizmos`, `gizmo` · #10 #12 | При сбое в стороннем моде уже полученные команды остаются доступны. Ошибочная кнопка отключается. Обработаны ошибки из отчётов с VFE Security и Hospitality. |
| `hediff` · #11 | Проверяется наличие части тела до установки импланта. |
| `colony` · #13 | В главном меню возвращается понятная причина отказа. |
| `assign` · #14 | Политики проверяются для всех выбранных пешек до изменения первой из них. |

### Что добавлено с версии 1.1.7 на GitHub

- Компактные значки без фоновой плашки можно перемещать. Анимация работает только у активных задач и профилировщика. Запись TPS по умолчанию выключена.
- Появились журнал долгих операций, сводка повторяющихся ошибок и краткие замеры нагрузки на процессор. При несовпадении списка модов загрузка сохранения ждёт решения игрока.
- В заданиях с несколькими наградами нужен явный выбор. Создание колонии оставляет посторонние диалоги игроку. Команда может требовать честного режима. Для изменения загруженной колонии тестам нужен отдельный флаг.

[Все изменения](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/CHANGELOG.ru.md) · [Описание API](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.12/docs/PROTOCOL.ru.md)
