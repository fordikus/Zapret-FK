СТРУКТУРА ФАЙЛОВ И БАТНИКОВ ZAPRET FK
====================================

[Корень]
  ZapretFK.bat         Главный запуск консольного интерфейса (меню, WARP, DNS, настройки)

[scripts\] — Быстрые сервисные батники (без входа в меню)
  zapret-start.bat     Запустить обход в фоне с выбранной в конфиге стратегией
  zapret-stop.bat      Остановить winws/winws2, службу zapret и драйвер WinDivert
  tg-proxy-start.bat   Запустить фоновую службу Telegram Прокси
  tg-proxy-stop.bat    Остановить фоновую службу Telegram Прокси
  status.bat           Показать статус всех служб, драйвера и порта прокси

[strategies\] — Отдельные батники стратегий
  general*.bat         Ручной запуск конкретной стратегии напрямую (для тестов
                       или работы через ярлык без консольного меню)

[lists\] — Списки доменов и IP
  list-general-user.txt   Свои сайты для обхода
  list-exclude-user.txt   Свои сайты-исключения
  ipset-exclude-user.txt  Свои IP-исключения
  ipset-aws-game.txt      Подсети AWS / GameLift для матчей Fortnite без WARP
  list-general.txt / ipset-all.txt  Общие базы Flowseal и обхода

[data\], [lua\], [bin\], [app\]
  data\zfk-cli-config.json        Сохранённые настройки (создаётся автоматически)
  data\flowseal-strategies.json   База стратегий Flowseal
  data\warp\                      Личные ключи и профили WARP / AmneziaWG (генерируются локально)
  lua\                            Lua-скрипты Flowseal 2.0 / zapret2 (blobs, antidpi, wssize)
  bin\                            Движки winws2.exe / winws.exe, WinDivert, warp (usque/amneziawg) и .bin
  app\                            Исполняемый файл ZapretFK.exe (не удалять)
