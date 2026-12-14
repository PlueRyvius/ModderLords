// Plain-English meanings for the exit codes crashes, failed starts and game crashes end with. A report's reason holds
// the code as the app wrote it ("exit 0xC0000005", "native exception 0xC0000005", "exit 1"); codeOf() picks it out.

const MEANING = {
  "0xC0000005": ["Access violation", "The game's own engine (C++) read or wrote memory it should not. No .NET stack trace, so the log bundle is the only lead. On servers usually a mod's map, scene or asset the server cannot load, or a mod built for another game version."],
  "0xE0434352": ["Unhandled .NET exception", "C# code threw an error nothing caught, usually a mod. The log bundle has the exception and its stack."],
  "0xC0000409": ["Fail-fast", "The process stopped itself on purpose after detecting something broken (Environment.FailFast, a corrupted stack, or a crash inside the crash handler)."],
  "0xC00000FD": ["Stack overflow", "Endless recursion, usually two mods or patches calling each other."],
  "0xC0000354": ["Debugger port closing", "Usually a second crash while the first one was still being handled. Treat it like the crash before it."],
  "0xC0000017": ["Out of memory", "The process ran out of memory."],
  "0x8007000E": ["Out of memory", "The process ran out of memory."],
  "0xC0000135": ["DLL not found", "A DLL the game or a mod needs is missing, often a dependency mod that is not installed."],
  "0xC0000142": ["DLL failed to start", "A DLL could not initialise, often a missing Visual C++ runtime or a broken install."],
  "0x80131506": [".NET runtime failure", "The .NET runtime itself failed, usually after memory was corrupted by native code."],
  "0xC000013A": ["Closed", "Ctrl+C or the console window was closed; not a crash."],
  "1": ["Exited with an error", "The program quit itself after an error it reported. The log says which."],
  "5": ["Access denied", "Windows refused something the server needed: a file, a folder or a port. Often antivirus or a folder without write access."],
};

/** The code in a reason or exit code: "0xC0000005", or a small number as text. */
export function codeOf(reason, exitCode) {
  const hex = /0x[0-9A-F]{8}/i.exec(reason ?? "");
  if (hex) return "0x" + hex[0].slice(2).toUpperCase();
  const n = Number(exitCode);
  if (!Number.isFinite(n)) return "?";
  return n < 0 || n > 0xffff ? "0x" + (n >>> 0).toString(16).toUpperCase().padStart(8, "0") : String(n);
}

/** [name, what it means], or null for a code the page does not know. */
export const meaningOf = (code) => MEANING[code] ?? null;
