[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3828798135) · [English changelog](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.14/CHANGELOG.md) · [История изменений](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.14/CHANGELOG.ru.md)

## English

This release includes the colony tools from Workshop 1.1.13 and fixes a connection problem in 1.1.14. On normal exit, the bridge removes its connection file unless another instance replaced it. A forced process termination can still leave the file behind.

- Check food, injuries and power with `care`. Use `verify` to see whether a pawn followed an order and `changes` to read only updated records.
- Stop a simulation run when a letter arrives or a visible threat appears. Queued letters stay hidden until delivery.
- Give a dashboard read-only access with a temporary observer key. Revoke it without disconnecting other clients.
- Inspect shared Harmony patches and separate queue time from command execution time.
- Usage statistics and error reports default on. Each has its own switch in mod settings. Reports omit exception messages and use a session ID. Local TPS recording defaults off.

For manual installation, close RimWorld and extract the **AgentBridge-1.1.14.zip** attachment into Mods. Enable one copy only. Workshop subscribers can update through Steam.

## Русский

В релиз вошли инструменты из версии 1.1.13 для Workshop и исправление подключения в 1.1.14. При обычном выходе мост удаляет свой файл подключения. Если другая копия игры уже заменила файл, он сохраняется. При принудительном завершении процесса файл может остаться.

- Команда `care` проверяет запасы еды, травмы и электросети. Через `verify` можно узнать, выполнил ли поселенец приказ, а через `changes` получить только изменившиеся записи.
- Симуляцию можно остановить при получении письма или появлении видимой угрозы. Письма в очереди остаются скрыты до доставки.
- Для панели в браузере можно выдать временный ключ только на чтение и отозвать его без отключения других клиентов.
- Диагностика показывает, какие моды меняют один метод через Harmony и сколько времени команда провела в очереди и на выполнении.
- Статистика использования и отчёты об ошибках включены по умолчанию. Их можно отключить отдельно в настройках мода. Отчёты используют идентификатор сеанса и исключают текст исключений. Локальная запись TPS по умолчанию выключена.

Для ручной установки закройте RimWorld и распакуйте прикреплённый **AgentBridge-1.1.14.zip** в Mods. Включите только одну копию мода. Подписчикам Workshop достаточно обновления через Steam.
