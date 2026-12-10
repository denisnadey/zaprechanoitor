## Интеграционные тесты Запрещатороинатора

Пройдено: 27 из 27

| Тест | Итог | Сек | Подробности |
|---|---|---|---|
| Installer installs and starts the service | PASS | 15.3 |  |
| Baseline: test programs reach the internet before blocking | PASS | 0.3 |  |
| Blocking a program adds WFP filters | PASS | 0.4 |  |
| Blocked program: TCP to an IP fails | PASS | 0.1 |  |
| Blocked program: TCP to a host name fails | PASS | 0.1 |  |
| Blocked program: raw UDP (DNS to 8.8.8.8) fails | PASS | 3.1 |  |
| Blocked program: loopback 127.0.0.1 still works | PASS | 0.1 |  |
| Other programs keep internet | PASS | 0.1 |  |
| Helper inside program folder is blocked | PASS | 0.1 |  |
| Child process from another folder is blocked | PASS | 2.9 |  |
| Grandchild through cmd.exe is blocked | PASS | 2.9 |  |
| Fast children that connect immediately are blocked (process frozen until filter is in place) | PASS | 1.1 |  |
| Separate program with its own Start menu shortcut is not swallowed | PASS | 0.5 |  |
| A helper can be released and stays released | PASS | 0.5 |  |
| Unrelated copy of the same probe in another folder is not affected | PASS | 0.1 |  |
| Already running program loses internet when blocked | PASS | 9.3 |  |
| Open connections are cut ("Оборвать сейчас") | PASS | 4.3 |  |
| Counter of stopped attempts grows | PASS | 4.4 |  |
| Temporary allow ("на 10 минут") lifts and restores the block | PASS | 15.5 |  |
| Toggle off and on | PASS | 0.7 |  |
| Block keeps working while the service is stopped (persistent filters) | PASS | 3.9 |  |
| Windows programs are refused with a friendly message | PASS | 0.2 |  |
| Zapretoinator refuses to block itself | PASS | 0.2 |  |
| UI renders all screens | PASS | 6.4 |  |
| UI starts, talks to the service and shows real cards | PASS | 8.6 |  |
| Release all gives internet back | PASS | 0.5 |  |
| Uninstaller removes every block | PASS | 4.2 |  |
