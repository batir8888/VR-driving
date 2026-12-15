package sim;

import com.sun.net.httpserver.HttpServer;
import java.nio.file.Paths;

/** Private loopback endpoint for one running Unity player. Closing its stdin releases the server. */
public final class PracticeHost {
    public static void main(String[] args) throws Exception {
        HttpServer server = HttpApi.start(0, Paths.get(args[0]), Paths.get(args[1]));
        try {
            System.out.println(server.getAddress().getPort());
            System.out.flush();
            while (System.in.read() != -1) { }
        } finally {
            server.stop(0);
        }
    }
}
