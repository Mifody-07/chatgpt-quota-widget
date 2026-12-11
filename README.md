# ChatGPT Quota Tray

Значок в трее Windows показывает, сколько процентов пятичасового лимита ChatGPT **осталось**. Например, `58` означает, что доступно ещё 58% лимита. Голубая полоска под числом показывает тот же остаток. Наведи указатель на значок, чтобы увидеть время до сброса.

## Быстрый запуск

1. Установи [PowerShell 7.2 или новее](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) и [Codex CLI для Windows](https://developers.openai.com/codex/cli). Скрипт ожидает `codex.exe` в `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin`. Если Codex установлен в другом месте, укажи путь к нему в `$startInfo.FileName` в `Get-ChatGptQuota.ps1`.
2. Запусти `codex login` и войди в аккаунт ChatGPT, для которого нужно показывать лимит. Отдельный API-ключ не нужен. Аккаунт должен иметь пятичасовое окно использования.
3. Скачай репозиторий через **Code → Download ZIP** и распакуй его. Открой терминал в папке с обоими файлами `.ps1`. Или получи ту же папку через Git:

   ```powershell
   git clone https://github.com/Mifody-07/chatgpt-quota-tray.git
   cd chatgpt-quota-tray
   ```

4. Запусти индикатор:

   ```powershell
   pwsh -NoProfile -STA -File .\Show-QuotaTray.ps1
   ```

Значок появится в области уведомлений. Если он скрыт, открой меню **˄** рядом с часами. Оставь процесс PowerShell запущенным. Чтобы завершить его, нажми правой кнопкой на значке и выбери **Выход**.

## Как обновляются данные

`Get-ChatGptQuota.ps1` запрашивает лимиты через локальный Codex App Server (`account/rateLimits/read`), выбирает окно длительностью 300 минут и вычисляет остаток: `100 − usedPercent`. Страницу ChatGPT открывать не требуется.

`Show-QuotaTray.ps1` делает запрос при запуске и затем каждые две минуты. Между запросами время до сброса пересчитывается локально. До первого успешного запроса виден `?`. При последующей ошибке значок сохраняет последнее значение, а подсказка показывает время, когда оно было получено.

## Проверка

**Получить реальные данные без значка:**

```powershell
pwsh -NoProfile -File .\Get-ChatGptQuota.ps1
```

Пример ответа: `{"remainingPercent":58,"resetsAt":1797030331}`. Первое поле содержит остаток в процентах, второе - момент сброса в Unix-секундах. Для сверки открой [Использование ChatGPT](https://chatgpt.com/settings/usage?tab=overview) и посмотри строку **Пятичасовой лимит**.

**Проверить внешний вид без входа в Codex:**

```powershell
pwsh -NoProfile -STA -File .\Show-QuotaTray.ps1 -PreviewPercent 100
```

В этом режиме можно подставить любое целое число от `0` до `100`. Запросы к аккаунту не выполняются. Для реальных данных закрой предпросмотр и запусти индикатор без `-PreviewPercent`.
