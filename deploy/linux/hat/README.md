# AgOpenWeb — the HAT bundle

For a Raspberry Pi 4B / CM4 with the AOW HAT ([AgOpenWeb-HAT](https://github.com/AgOpenGPS-Official/AgOpenWeb-HAT)),
where `aow-hatd` is the steer, GPS and IMU module on the unit itself. The HAT's own installer
and updater put this bundle on the unit; by hand it is:

```bash
tar xzf agopenweb-hat-linux-arm64.tar.gz && cd agopenweb-hat-linux-arm64
sudo ./install.sh --from app
```

It is the same AgOpenWeb as every other build, from the same source, with two differences:

- **Headless only.** The unit never shows a window: the map is drawn in the tablet's browser
  (`http://<unit>:5174`), and a desktop on the Pi would share its processor with the steering
  loop. The launcher and its WebView packages are not in the build, and `--launcher` does
  nothing here.
- **Settings for a first install** (`appsettings.seed.json`). They become the unit's
  `appsettings.json` only where it has none: an update, or a unit already set up, keeps its own.
  The file names no setting yet (the app finds the HAT's modules on the unit by itself); what a
  HAT unit should start with goes in it.

Everything else (the service, its paths, logs, the libraries it needs, removing it with
`sudo ./uninstall.sh`) is as the Linux bundle's service: see `deploy/linux/README.md` in the
AgOpenWeb repository.
