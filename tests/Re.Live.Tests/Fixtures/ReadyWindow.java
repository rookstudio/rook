import java.awt.Frame;
import java.awt.GraphicsEnvironment;
import java.awt.Toolkit;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.stream.Collectors;

public final class ReadyWindow {
    public static void main(String[] args) throws Exception {
        if (GraphicsEnvironment.isHeadless()) {
            throw new IllegalStateException("xvfb-run left the JVM headless");
        }

        var frame = new Frame("ReLauncherEx JVM smoke");
        frame.setSize(320, 200);
        frame.setVisible(true);
        Toolkit.getDefaultToolkit().sync();

        var leaf = new ProcessBuilder("/bin/sh", "-c", "exec sleep 600").start();
        var self = ProcessHandle.current();
        var descendants = self.descendants()
            .map(handle -> Long.toString(handle.pid()))
            .collect(Collectors.joining(","));
        var ready = "READY java=" + self.pid() + " leaf=" + leaf.pid()
            + " descendants=" + descendants + System.lineSeparator();

        var marker = Path.of(args[0]);
        var partial = Path.of(args[0] + ".partial");
        Files.writeString(partial, ready);
        Files.move(partial, marker, StandardCopyOption.ATOMIC_MOVE,
            StandardCopyOption.REPLACE_EXISTING);
        System.out.print(ready);
        System.out.flush();

        Thread.sleep(Long.MAX_VALUE);
    }
}
