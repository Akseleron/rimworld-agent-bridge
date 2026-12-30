[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3828798135) · [English changelog](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.15/CHANGELOG.md) · [История изменений](https://github.com/Akseleron/rimworld-agent-bridge/blob/v1.1.15/CHANGELOG.ru.md)

## English

**Unix startup** ([#15](https://github.com/Akseleron/rimworld-agent-bridge/issues/15), [#16](https://github.com/Akseleron/rimworld-agent-bridge/issues/16)). The bridge could stop before publishing the local connection details when the runtime failed to create a named mutex. Game instances now coordinate through an empty file next to the connection descriptor. The `.lock` file can remain after exit. It contains no token.

**Quest rewards** ([#17](https://github.com/Akseleron/rimworld-agent-bridge/issues/17)). One missing relic could make the entire quest list unreadable. The bridge now skips the affected choice and keeps the original numbers of the other choices. Use the returned `choices[].index` even if the first number is greater than zero. An unavailable choice is rejected before the quest changes.

Restart RimWorld after Steam updates the mod. For manual installation, close the game and unpack **AgentBridge-1.1.15.zip** into Mods. Enable only one copy.

## Русский

**Запуск на Unix** ([#15](https://github.com/Akseleron/rimworld-agent-bridge/issues/15), [#16](https://github.com/Akseleron/rimworld-agent-bridge/issues/16)). Если среда выполнения не могла создать именованный мьютекс, мост останавливался до записи данных подключения. Теперь копии игры согласуют доступ через пустой файл рядом с файлом подключения. После выхода может остаться файл `.lock`. В нём нет токена.

**Награды за задания** ([#17](https://github.com/Akseleron/rimworld-agent-bridge/issues/17)). Из-за одной отсутствующей реликвии мог пропасть весь список заданий. Теперь мост пропускает повреждённый вариант и сохраняет исходные номера остальных. В `quest-accept` передавайте номер из `choices[].index`, даже если первый номер больше нуля. Мост отклонит недоступный вариант до изменения задания.

После обновления через Steam перезапустите RimWorld. Для ручной установки закройте игру и распакуйте **AgentBridge-1.1.15.zip** в Mods. Включите только одну копию.
