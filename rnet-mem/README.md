read
```
rnet-mem 1.0.0+0252c7a14c6e03d46207262594662da50ca58f54
Copyright (C) 2026 rnet-mem

  -t, --target          Required. Target process name or PID.

  -u, --unmanaged       Whether the target is a native app

  -a, --address         Required. Address (hex, e.g. 0x7ffdf00) to read from

  -n, --length          Required. Amount of bytes to read

  --look-behind         Amount of bytes to print BEFORE the address

  --resolve-vftables    Resolve 8-byte QWORDs as method-table addresses and append resolved type names

  --launchdebugger      Launch debugger and wait for it to attach.

  --help                Display this help screen.

  --version             Display version information.
```

write
```
rnet-mem 1.0.0+0252c7a14c6e03d46207262594662da50ca58f54
Copyright (C) 2026 rnet-mem

  -t, --target        Required. Target process name or PID.

  -u, --unmanaged     Whether the target is a native app

  -a, --address       Required. Address (hex) to write to

  -b, --bytes         Required. Non-empty hex string of bytes to write (e.g. deadbeef)

  --launchdebugger    Launch debugger and wait for it to attach.

  --help              Display this help screen.

  --version           Display version information.
```
