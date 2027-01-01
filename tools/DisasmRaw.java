// Ghidra headless post-script for a raw 16-bit binary: disassembles from the given offsets
// (following jumps and calls) and writes a listing with the undisassembled bytes between.
// Usage: -postScript DisasmRaw.java <output-file> <hex offsets...>
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.CodeUnit;
import ghidra.program.model.listing.Instruction;
import java.io.PrintWriter;

public class DisasmRaw extends GhidraScript {
    @Override
    public void run() throws Exception {
        String[] args = getScriptArgs();
        Address base = currentProgram.getMinAddress();
        for (int i = 1; i < args.length; i++) disassemble(base.add(Long.parseLong(args[i], 16)));
        try (PrintWriter out = new PrintWriter(args[0])) {
            StringBuilder data = new StringBuilder();
            long dataStart = 0;
            for (CodeUnit u : currentProgram.getListing().getCodeUnits(true)) {
                long offset = u.getAddress().subtract(base);
                if (u instanceof Instruction) {
                    if (data.length() > 0) {
                        out.printf("%04x  db%s%n", dataStart, data);
                        data.setLength(0);
                    }
                    out.printf("%04x  %s%n", offset, u.toString());
                } else {
                    if (data.length() == 0) dataStart = offset;
                    for (byte b : u.getBytes()) data.append(String.format(" %02x", b & 0xff));
                    if (data.length() >= 48) {
                        out.printf("%04x  db%s%n", dataStart, data);
                        data.setLength(0);
                    }
                }
            }
            if (data.length() > 0) out.printf("%04x  db%s%n", dataStart, data);
        }
    }
}
