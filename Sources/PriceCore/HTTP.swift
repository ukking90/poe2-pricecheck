import Foundation

/// 네트워크 공통. 응답을 디스크에 캐시하지 않도록 ephemeral 세션 + URLCache 끔.
enum HTTP {
    static let userAgent = "poe2-pricecheck-mac/0.1"

    static let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.urlCache = nil
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        c.httpCookieStorage = nil
        c.httpShouldSetCookies = false
        c.timeoutIntervalForRequest = 12
        c.httpMaximumConnectionsPerHost = 2
        return URLSession(configuration: c)
    }()

    static func request(_ url: URL, method: String = "GET", json: Any? = nil, cookie: String? = nil) throws -> URLRequest {
        var r = URLRequest(url: url)
        r.httpMethod = method
        r.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        r.setValue("application/json", forHTTPHeaderField: "Accept")
        if let json {
            r.httpBody = try JSONSerialization.data(withJSONObject: json, options: [.sortedKeys])
            r.setValue("application/json", forHTTPHeaderField: "Content-Type")
        }
        // 로그인 쿠키는 사용자가 설정에 넣은 경우에만, 헤더로만 보낸다(로그에 남기지 않음).
        if let cookie, !cookie.isEmpty {
            r.setValue("POESESSID=\(cookie)", forHTTPHeaderField: "Cookie")
        }
        return r
    }

    static func send(_ req: URLRequest) async throws -> (Data, HTTPURLResponse) {
        do {
            let (data, resp) = try await session.data(for: req)
            guard let http = resp as? HTTPURLResponse else { throw PriceError.network("응답 없음") }
            return (data, http)
        } catch let e as PriceError {
            throw e
        } catch {
            throw PriceError.network(error.localizedDescription)
        }
    }

    static func headers(_ r: HTTPURLResponse) -> [String: String] {
        var out: [String: String] = [:]
        for (k, v) in r.allHeaderFields {
            if let k = k as? String, let v = v as? String { out[k] = v }
        }
        return out
    }
}
