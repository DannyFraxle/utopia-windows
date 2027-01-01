// Ghidra headless post-script: writes decompiled C, disassembly and a function index.
// Usage: -postScript ExportC.java <output-directory>
import ghidra.app.script.GhidraScript;
import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileResults;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.Instruction;
import java.io.PrintWriter;

public class ExportC extends GhidraScript {
    @Override
    public void run() throws Exception {
        String out = getScriptArgs()[0];
        String name = currentProgram.getName().replace('.', '_');
        DecompInterface dec = new DecompInterface();
        dec.openProgram(currentProgram);
        try (PrintWriter c = new PrintWriter(out + "/" + name + ".c");
             PrintWriter a = new PrintWriter(out + "/" + name + ".asm");
             PrintWriter idx = new PrintWriter(out + "/" + name + ".functions.txt")) {
            for (Function f : currentProgram.getFunctionManager().getFunctions(true)) {
                idx.println(f.getEntryPoint() + " " + f.getName() + " " + f.getBody().getNumAddresses());
                DecompileResults r = dec.decompileFunction(f, 60, monitor);
                c.println("// ---- " + f.getEntryPoint() + " ----");
                c.println(r.decompileCompleted() ? r.getDecompiledFunction().getC() : "// failed: " + r.getErrorMessage());
            }
            for (Instruction i : currentProgram.getListing().getInstructions(true)) {
                a.println(i.getAddress() + "  " + i);
            }
        }
    }
}
