# Значок в трее Windows

Для горизонтальной панели задач используй скрипт `Show-QuotaTray.ps1`. Значок рядом с часами поочерёдно показывает остаток лимита и время до сброса. Каждое значение видно 15 секунд.

## Установка

1. Настрой [Codex CLI](README.md#настройка-codex-cli).
2. Установи [PowerShell 7.2 или новее](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows).
3. Скачай [архив исходного кода](https://github.com/Mifody-07/chatgpt-quota-tray/archive/refs/heads/main.zip).
4. Извлеки все файлы из архива.
5. Открой PowerShell в папке с файлами `Get-ChatGptQuota.ps1` и `Show-QuotaTray.ps1`.
6. Проверь путь к Codex CLI командой `where.exe codex.exe`.

Скрипт ищет `codex.exe` в `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin`. Если путь другой, укажи полный путь к файлу в `$startInfo.FileName` в `Get-ChatGptQuota.ps1`.

## Запуск

Выполни команду:

```powershell
pwsh -NoProfile -STA -File .\Show-QuotaTray.ps1
```

Оставь окно PowerShell открытым. Если значок не виден, открой список скрытых значков рядом с часами.

## Управление

| Задача | Действие |
| --- | --- |
| Посмотреть оба значения | Наведи указатель на значок. |
| Обновить данные | Нажми на значок левой кнопкой мыши. |
| Изменить интервал показа на 10 секунд | Добавь `-SwitchSeconds 10` к команде запуска. |
| Закрыть скрипт | В меню значка выбери **Выход**. |

Скрипт проверяет лимит каждые 2 минуты. До первой успешной проверки значок показывает `?`. При ошибке скрипт сохраняет последнее значение. В подсказке указано время его получения.

## Проверка

Чтобы проверить данные без значка, выполни команду:

```powershell
pwsh -NoProfile -File .\Get-ChatGptQuota.ps1
```

Пример ответа: `{"remainingPercent":58,"resetsAt":1797030331}`. Поле `remainingPercent` содержит остаток лимита в процентах. Поле `resetsAt` содержит время сброса в секундах Unix.

Чтобы проверить значок без входа в ChatGPT, выполни команду:

```powershell
pwsh -NoProfile -STA -File .\Show-QuotaTray.ps1 -PreviewPercent 100
```

Параметр `-PreviewPercent` принимает целое число от 0 до 100. Для показа реальных данных перезапусти скрипт без этого параметра.
