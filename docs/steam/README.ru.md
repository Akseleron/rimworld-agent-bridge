# Материалы для Steam Workshop

- `description.bbcode` — текст страницы (английский + русский раздел). Вставляется в поле описания на странице предмета
  в Steam (Мастерская → предмет → «Изменить название и описание»).
- `../media/1-orders.png`, `2-map.png`, `3-control.png` — скриншоты 1920×1080: страница предмета → «Добавить/изменить
  изображения и видео». Пересобрать: `python docs/media/make_screens.py` (исходные кадры игры — `docs/media/src/`).
- `../../About/Preview.png` — обложка (из `About/Preview.svg`). При обновлении через SteamUGC существующее превью сохраняется. Только явный флаг `--update-preview` заменяет его.
- `mockup.png` — примерный вид страницы (`python docs/steam/mockup.py`).

Публикация с двуязычной записью в журнале изменений — `python Tools/steam_upload.py --notes-file docs/steam/changes-1.1.12.txt`. Сначала соберите и проверьте пакет через `Tools/make_release.py`.
