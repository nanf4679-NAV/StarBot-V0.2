package app.agy.workbench;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.Locale;
import javax.net.ssl.*;
import org.json.JSONObject;

/**
 * Dual-path client: connects to the paired LAN PC first when available,
 * and seamlessly fails over to the user's configured standby server when the PC is offline.
 */
final class Link {
    final String host;
    String pin;
    String token;

    private volatile String serverBase = "";
    private volatile String serverPin = "";
    private volatile String serverToken = "";
    private volatile long pcDownUntil = 0L;

    Link(String address, String expected, String secret) throws Exception {
        String trimmed = address == null ? "" : address.trim();
        if (!trimmed.isEmpty()) {
            validateLanHost(trimmed);
        }
        host = trimmed;
        pin = expected == null ? "" : expected.trim().toLowerCase(Locale.ROOT);
        token = secret == null ? "" : secret.trim();
    }

    Link(String address, String expected, String secret, String relayUrl, String relayPin, String relayToken) throws Exception {
        this(address, expected, secret);
        if (relayUrl != null && !relayUrl.trim().isEmpty()) {
            configureRelay(relayUrl, relayPin, relayToken);
        }
        if (!hasPc() && !hasServer()) {
            throw new IOException("请先连接电脑或配置接力服务器。");
        }
    }

    static void validateLanHost(String trimmed) throws IOException {
        String[] parts = trimmed.split("\\.", -1);
        if (parts.length != 4) throw new IOException("请输入电脑显示的局域网地址。");
        int[] octets = new int[4];
        for (int i = 0; i < 4; i++) {
            if (!parts[i].matches("0|[1-9][0-9]{0,2}")) throw new IOException("地址格式有误。");
            octets[i] = Integer.parseInt(parts[i]);
            if (octets[i] > 255) throw new IOException("地址格式有误。");
        }
        if (!(trimmed.equals("127.0.0.1") || octets[0] == 10
                || (octets[0] == 192 && octets[1] == 168)
                || (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31))) {
            throw new IOException("请输入电脑显示的局域网地址。");
        }
    }

    synchronized void configureRelay(String url, String expectedPin, String relaySecret) throws IOException {
        String clean = url == null ? "" : url.trim();
        while (clean.endsWith("/")) clean = clean.substring(0, clean.length() - 1);
        if (clean.isEmpty()) {
            serverBase = "";
            serverPin = "";
            serverToken = "";
            return;
        }
        URI parsed;
        try {
            parsed = new URI(clean);
        } catch (URISyntaxException e) {
            throw new IOException("服务器地址格式无效。");
        }
        String scheme = parsed.getScheme() == null ? "" : parsed.getScheme().toLowerCase(Locale.ROOT);
        String h = parsed.getHost();
        boolean loopbackHttp = "http".equals(scheme) && ("127.0.0.1".equals(h) || "localhost".equals(h) || "10.0.2.2".equals(h));
        if ((!"https".equals(scheme) && !loopbackHttp) || h == null || h.isEmpty() || parsed.getUserInfo() != null) {
            throw new IOException("接力服务器请使用 HTTPS 地址（例如 https://agy.example.com:17935）。");
        }
        String cleanPin = expectedPin == null ? "" : expectedPin.trim().toLowerCase(Locale.ROOT).replace(":", "");
        if (!cleanPin.isEmpty() && !cleanPin.matches("[0-9a-f]{64}")) {
            throw new IOException("服务器证书指纹须为 64 位十六进制 SHA-256。");
        }
        serverBase = clean;
        serverPin = cleanPin;
        serverToken = (relaySecret == null || relaySecret.trim().isEmpty()) ? token : relaySecret.trim();
    }

    boolean hasPc() {
        return !host.isEmpty() && !pin.isEmpty() && !token.isEmpty();
    }

    boolean hasServer() {
        String auth = !serverToken.isEmpty() ? serverToken : token;
        return !serverBase.isEmpty() && !auth.isEmpty();
    }

    String activeServerUrl() {
        return serverBase;
    }

    String activeServerPin() {
        return serverPin;
    }

    boolean isPcTemporarilyDown() {
        return pcDownUntil > System.currentTimeMillis();
    }

    static String hex(byte[] bytes) {
        StringBuilder out = new StringBuilder();
        for (byte b : bytes) out.append(String.format(Locale.ROOT, "%02x", b & 255));
        return out.toString();
    }

    static String hash(String text) throws Exception {
        return hex(MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8)));
    }

    static String random() {
        byte[] bytes = new byte[32];
        new SecureRandom().nextBytes(bytes);
        return hex(bytes);
    }

    private static JSONObject readResponse(HttpURLConnection c) throws Exception {
        int status = c.getResponseCode();
        InputStream stream = status >= 400 ? c.getErrorStream() : c.getInputStream();
        if (stream == null) throw new IOException("服务端没有返回内容。");
        ByteArrayOutputStream data = new ByteArrayOutputStream();
        try (InputStream in = stream) {
            byte[] buf = new byte[16384];
            int n;
            while ((n = in.read(buf)) != -1) {
                if (data.size() + n > 11000000) throw new IOException("返回内容太大。");
                data.write(buf, 0, n);
            }
        }
        JSONObject result = new JSONObject(data.toString("UTF-8"));
        if (status == 502) {
            throw new ConnectException(result.optString("error", "电脑暂时没有响应。"));
        }
        if (status / 100 != 2) {
            throw new ProtocolRequestException(status, result.optString("error", "请求失败 " + status));
        }
        return result;
    }

    private static final class ProtocolRequestException extends IOException {
        final int status;
        ProtocolRequestException(int status, String message) {
            super(message);
            this.status = status;
        }
    }

    private JSONObject requestPc(String path, JSONObject body, boolean authenticated, int connectTimeoutMs) throws Exception {
        if (host.isEmpty()) throw new ConnectException("未配置电脑局域网地址。");
        if (authenticated && (pin.isEmpty() || token.isEmpty())) throw new IOException("请先配对。");
        final boolean first = !authenticated && path.equals("/pair") && pin.isEmpty();
        X509TrustManager trust = new X509TrustManager() {
            public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
            public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
                throw new CertificateException();
            }
            public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                if (chain == null || chain.length == 0) throw new CertificateException();
                try {
                    chain[0].checkValidity();
                    String value = hex(MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded()));
                    synchronized (Link.this) {
                        if (first && pin.isEmpty()) pin = value;
                        if (!value.equals(pin)) throw new CertificateException("电脑身份已变化，请重新配对。");
                    }
                } catch (GeneralSecurityException e) {
                    throw new CertificateException(e);
                }
            }
        };
        SSLContext ssl = SSLContext.getInstance("TLS");
        ssl.init(null, new TrustManager[]{trust}, null);
        HttpsURLConnection c = (HttpsURLConnection) new URL("https://" + host + ":17934" + path).openConnection(Proxy.NO_PROXY);
        c.setSSLSocketFactory(ssl.getSocketFactory());
        c.setHostnameVerifier((hostname, session) -> hostname.equals(host) && !pin.isEmpty());
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(connectTimeoutMs);
        c.setReadTimeout(16000);
        try {
            if (authenticated) c.setRequestProperty("X-Device-Token", token);
            if (body != null) {
                c.setRequestMethod("POST");
                c.setDoOutput(true);
                c.setRequestProperty("Content-Type", "application/json");
                try (OutputStream output = c.getOutputStream()) {
                    output.write(body.toString().getBytes(StandardCharsets.UTF_8));
                }
            }
            return readResponse(c);
        } finally {
            c.disconnect();
        }
    }

    private JSONObject requestServer(String path, JSONObject body) throws Exception {
        String base = serverBase;
        String pinned = serverPin;
        String secret = !serverToken.isEmpty() ? serverToken : token;
        if (base.isEmpty() || secret.isEmpty()) {
            throw new IOException("电脑当前不在线，且尚未配置接力服务器。");
        }
        URL target = new URL(base + path);
        HttpURLConnection c = (HttpURLConnection) target.openConnection(Proxy.NO_PROXY);
        if (c instanceof HttpsURLConnection && !pinned.isEmpty()) {
            HttpsURLConnection https = (HttpsURLConnection) c;
            final String expected = pinned;
            X509TrustManager trust = new X509TrustManager() {
                public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
                public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    throw new CertificateException();
                }
                public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    if (chain == null || chain.length == 0) throw new CertificateException();
                    try {
                        chain[0].checkValidity();
                        String value = hex(MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded()));
                        if (!value.equals(expected)) throw new CertificateException("接力服务器证书指纹不匹配。");
                    } catch (GeneralSecurityException e) {
                        throw new CertificateException(e);
                    }
                }
            };
            SSLContext ssl = SSLContext.getInstance("TLS");
            ssl.init(null, new TrustManager[]{trust}, null);
            https.setSSLSocketFactory(ssl.getSocketFactory());
            https.setHostnameVerifier((hostname, session) -> hostname.equalsIgnoreCase(target.getHost()));
        }
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(5500);
        c.setReadTimeout(25000);
        try {
            c.setRequestProperty("X-Device-Token", secret);
            if (body != null) {
                c.setRequestMethod("POST");
                c.setDoOutput(true);
                c.setRequestProperty("Content-Type", "application/json");
                try (OutputStream output = c.getOutputStream()) {
                    output.write(body.toString().getBytes(StandardCharsets.UTF_8));
                }
            }
            return readResponse(c);
        } finally {
            c.disconnect();
        }
    }

    JSONObject requestPcOnly(String path, JSONObject body) throws Exception {
        if (!hasPc()) {
            throw new IOException("当前开启了「仅本地」隐私保护，尚未配置电脑局域网连接，消息未发往云服务器，草稿已保留在平板本地。");
        }
        try {
            JSONObject res = requestPc(path, body, true, 4500);
            pcDownUntil = 0L;
            return res;
        } catch (ProtocolRequestException e) {
            throw e;
        } catch (Exception pcOffline) {
            pcDownUntil = System.currentTimeMillis() + 5000L;
            throw new IOException("当前开启了「仅本地」隐私保护，电脑当前离线，消息不会发往接力服务器，草稿已保留在本地等待电脑上线。");
        }
    }

    JSONObject request(String path, JSONObject body, boolean authenticated) throws Exception {
        if (!authenticated) {
            return requestPc(path, body, false, 5500);
        }
        if (hasPc() && hasServer()) {
            long now = System.currentTimeMillis();
            if (now >= pcDownUntil) {
                try {
                    JSONObject res = requestPc(path, body, true, pcDownUntil > 0L ? 1400 : 3200);
                    pcDownUntil = 0L;
                    return res;
                } catch (ProtocolRequestException e) {
                    throw e;
                } catch (Exception pcOffline) {
                    pcDownUntil = System.currentTimeMillis() + 5000L;
                    return requestServer(path, body);
                }
            }
            return requestServer(path, body);
        }
        if (hasPc()) {
            return requestPc(path, body, true, 5500);
        }
        return requestServer(path, body);
    }

    byte[] requestRawBytes(String path) throws Exception {
        String base = serverBase;
        String pinned = serverPin;
        String secret = !serverToken.isEmpty() ? serverToken : token;
        if (base.isEmpty() || secret.isEmpty()) {
            throw new IOException("尚未连接云端中转服务器。");
        }
        URL target = new URL(base + path);
        HttpURLConnection c = (HttpURLConnection) target.openConnection(Proxy.NO_PROXY);
        if (c instanceof HttpsURLConnection && !pinned.isEmpty()) {
            HttpsURLConnection https = (HttpsURLConnection) c;
            final String expected = pinned;
            X509TrustManager trust = new X509TrustManager() {
                public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
                public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    throw new CertificateException();
                }
                public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                    if (chain == null || chain.length == 0) throw new CertificateException();
                    try {
                        chain[0].checkValidity();
                        String value = hex(MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded()));
                        if (!value.equals(expected)) throw new CertificateException("接力服务器证书指纹不匹配。");
                    } catch (GeneralSecurityException e) {
                        throw new CertificateException(e);
                    }
                }
            };
            SSLContext ssl = SSLContext.getInstance("TLS");
            ssl.init(null, new TrustManager[]{trust}, null);
            https.setSSLSocketFactory(ssl.getSocketFactory());
            https.setHostnameVerifier((hostname, session) -> hostname.equalsIgnoreCase(target.getHost()));
        }
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(5000);
        c.setReadTimeout(10000);
        try {
            c.setRequestProperty("X-Device-Token", secret);
            int status = c.getResponseCode();
            if (status == 204) return null;
            if (status / 100 != 2) throw new IOException("画面拉取失败 HTTP " + status);
            try (InputStream in = c.getInputStream(); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                byte[] buf = new byte[16384];
                int n;
                while ((n = in.read(buf)) != -1) {
                    if (out.size() + n > 4000000) throw new IOException("画面帧过大");
                    out.write(buf, 0, n);
                }
                return out.toByteArray();
            }
        } finally {
            c.disconnect();
        }
    }

    void verifyServer() throws Exception {
        JSONObject res = requestServer("/paired", null);
        if (!res.optBoolean("paired", false)) {
            throw new IOException("接力服务器未确认访问令牌。");
        }
    }

    String begin(String name) throws Exception {
        token = random();
        String proof = random(), id = hash(token);
        String challenge = requestPc("/pair", new JSONObject().put("name", name).put("id", id).put("proof", hash(proof)), false, 5500)
                .getString("challenge");
        if (!challenge.matches("[a-f0-9]{64}")) throw new IOException("配对响应无效。");
        requestPc("/pair-confirm", new JSONObject().put("id", id).put("proof", proof), false, 5500);
        long integer = Long.parseLong(hash(pin + ":" + id + ":" + challenge + ":" + proof).substring(0, 12), 16);
        return String.format(Locale.ROOT, "%08d", integer % 100000000);
    }

    boolean approved() throws Exception {
        return requestPc("/pair-state", new JSONObject().put("id", hash(token)), false, 5500).optBoolean("paired");
    }
}
