# Regressionstests

- Informiere den Nutzer bei jeder Änderung an Tests, Sollwerten, Testdaten oder Testautomatisierung. Nenne betroffene Dateien, den Grund und geänderte Erwartungen. Melde auch entfernte oder übersprungene Tests ausdrücklich.
- Bei einem Fehlschlag zuerst die Ursache im Produktcode prüfen. Bestehende Erwartungen nur bei einer beabsichtigten fachlichen Änderung anpassen. Tests weder automatisch neu schreiben noch zum Bestehen abschwächen.
- Bei Funktionsänderungen reproduzierbare Regressionstests ergänzen. Keine privaten Daten als Testdaten verwenden.
- Vor Abschluss `npm test` und `dotnet run --project windows/RocketViewer.Checks -c Release` ausführen. Bei Desktop-Änderungen zusätzlich `dotnet build windows/RocketViewer.Desktop -c Release` prüfen. Nicht ausgeführte Prüfungen benennen.
