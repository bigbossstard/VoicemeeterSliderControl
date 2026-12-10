# Voicemeeter Slider Control

Windows-приложение для управления параметрами Voicemeeter с физических потенциометров Arduino.

## Возможности

- Получение значений потенциометров через USB/COM.
- Преобразование ADC 0–1023 в диапазон Gain от −60 до +12 dB.
- Назначение слайдеров на входные каналы и шины VoiceMeeter.
- OSD с названием управляемого канала и текущим Gain.
- Автоматическое восстановление COM-подключения после отключения устройства.
- Автозапуск Windows и сохранение конфигурации пользователя.

## Структура репозитория

~~~text
src/VoicemeeterSliderControl/   Исходный код Windows-приложения
tests/SmokeTests/                Автоматические smoke-тесты
firmware/arduino/slider_controller/
                                Прошивка Arduino
.github/workflows/               CI и публикация релизов
~~~

## Требования

- Windows 10/11 x64.
- Установленный VoiceMeeter Potato.
- Arduino с прошивкой из firmware/arduino/slider_controller/.
- Для сборки: .NET 10 SDK.

## Подключение к VoiceMeeter

Приложение использует установленную вместе с VoiceMeeter библиотеку Remote API. Путь к DLL определяется автоматически, без привязки к конкретному диску или пользовательскому каталогу:

1. Каталог запущенного процесса VoiceMeeter.
2. Записи App Paths в обеих разрядностях реестра Windows.
3. Записи установленных приложений в HKLM и HKCU, Registry32 и Registry64.
4. Стандартные каталоги установки VB-Audio.
5. Каталоги из PATH и каталог самого приложения.

Remote API загружается по найденному абсолютному пути. Приложение выполняет Login один раз, запускает Potato через API, только если движок ещё не запущен, проверяет фактический тип VoiceMeeter и вызывает Logout при завершении.

Сторонняя обёртка, требующая единственный фиксированный GUID в Uninstall-реестре, не используется.

## Конфигурация и журнал

Пользовательская конфигурация хранится отдельно от каталога приложения:

- %APPDATA%\\VoicemeeterSliderControl\\config.json

Журнал приложения:

- %LOCALAPPDATA%\\VoicemeeterSliderControl\\Logs\\application.log

Файлы журнала автоматически ротируются при достижении 1 MB; сохраняются три предыдущих файла.

## Сборка

Из корня репозитория:

~~~powershell
dotnet restore VoicemeeterSliderControl.sln
dotnet build VoicemeeterSliderControl.sln -c Release
dotnet run --project tests/SmokeTests/SmokeTests.csproj -c Release
dotnet publish src/VoicemeeterSliderControl/VoicemeeterSliderControl.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false -o publish
~~~

## Публикация релиза

1. Обновить версию в src/VoicemeeterSliderControl/VoicemeeterSliderControl.csproj.
2. Создать ветку release/X.Y.Z, где версия совпадает с проектом.
3. Отправить ветку в GitHub.

GitHub Actions соберёт приложение, выполнит smoke-тесты, создаст portable Windows x64 ZIP, SHA-256 контрольные суммы и GitHub Release с тегом X.Y.Zv.

Сборка основной ветки и pull request в main также проходят автоматические smoke-тесты.

## Прошивка Arduino

Прошивка отправляет полные строки значений потенциометров через Serial на скорости 115200 бод. Формат строки:

~~~text
ADC0|ADC1|ADC2|...\n
~~~
