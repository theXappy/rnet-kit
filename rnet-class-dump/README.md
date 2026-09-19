rnet-class-dump 1.2026.0711.1214
Copyright (C) 2026 author

ERROR(S):
  Option 'h' is unknown.

  -l, --filters_list    Path to the type identifiers filters file. Can't be used
                        with -f.

  -f, --filter          Single filter to use. Can't be used with -l.

  -t, --target          Target process name. Partial names are allowed but a
                        single match is expected. e.g. "notep" for notepad.
                        Can't be used with -s.

  --vessel              Use vessel mode: launch rnet-vessel.exe as the target
                        process. Can't be used with -t.

  -u, --unmanaged       Whether the target is an native app

  -v, --verbose         Enable verbose output.

  -d, --dll             Path to DLL to inject before dumping. Can be specified
                        multiple times.

  --launchdebugger      Launch debugger and wait for it to attach.

  --help                Display this help screen.

  --version             Display version information.

