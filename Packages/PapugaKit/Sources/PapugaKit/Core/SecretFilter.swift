import Foundation

/// Finds text that must never be stored or leave the Mac (speech context, typing history): emails, API keys and tokens, private keys,
/// card numbers, password-like and random-looking strings. Rules follow detect-secrets and gitleaks:
/// known key formats first, then a password shape and a high-entropy check per word.
public enum SecretFilter {
    private static let patterns: [NSRegularExpression] = [
        #"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"#, // email
        #"://[^/\s:@]+:[^/\s@]+@"#, // URL with a password
        #"\b(?:sk|pk|rk)[-_][A-Za-z0-9_-]{12,}"#, // OpenAI, Anthropic, Stripe
        #"\bgh[pousr]_[A-Za-z0-9]{20,}"#, // GitHub
        #"github_pat_[A-Za-z0-9_]{10,}"#,
        #"\bxox[abprs]-[A-Za-z0-9-]{10,}"#, // Slack
        #"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b"#, // AWS
        #"AIza[0-9A-Za-z_-]{30,}"#, // Google
        #"glpat-[A-Za-z0-9_-]{16,}"#, // GitLab
        #"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+"#, // JWT
        #"-----BEGIN [A-Z ]*KEY-----"#,
        #"\b(?:\d[ -]?){12,18}\d\b"#, // card number
    ].map { try! NSRegularExpression(pattern: $0) }

    private static let passwordSymbols = CharacterSet(charactersIn: "!@#$%^&*_+=?~|<>;")
    /// Lowercase snake_case of three or more parts, such as gpt_4o_mini: vocabulary, not a password.
    private static let identifier = try! NSRegularExpression(pattern: #"^[a-z][a-z0-9]*(?:_[a-z0-9]+){2,}$"#)

    public static func looksSecret(_ text: String) -> Bool {
        let range = NSRange(text.startIndex..., in: text)
        if patterns.contains(where: { $0.firstMatch(in: text, range: range) != nil }) { return true }
        return text.split(whereSeparator: \.isWhitespace).contains { isSecretWord(String($0)) }
    }

    /// Free text without its secret-looking words; empty when what is left still looks secret.
    public static func redacted(_ text: String) -> String {
        let kept = text.split(whereSeparator: \.isWhitespace).map(String.init).filter { !looksSecret($0) }
        let result = kept.joined(separator: " ")
        return looksSecret(result) ? "" : result
    }

    private static func isSecretWord(_ raw: String) -> Bool {
        let word = raw.trimmingCharacters(in: CharacterSet(charactersIn: ",.;:()\"'"))
        let hasLetter = word.rangeOfCharacter(from: .letters) != nil
        let hasDigit = word.rangeOfCharacter(from: .decimalDigits) != nil
        // A password: letters, digits and a symbol together.
        // Short parts only: a token such as dop_v1_<64 hex> has the same shape and stays a secret.
        if identifier.firstMatch(in: word, range: NSRange(word.startIndex..., in: word)) != nil,
           word.split(separator: "_").allSatisfy({ $0.count <= 10 }) { return false }
        if word.count >= 8, hasLetter, hasDigit, word.rangeOfCharacter(from: passwordSymbols) != nil { return true }
        // A key or hash: long, letters with digits, and random.
        guard word.count >= 16, hasLetter, hasDigit else { return false }
        let isHex = word.allSatisfy(\.isHexDigit)
        return entropy(word) >= (isHex ? 3.0 : 3.5)
    }

    /// Shannon entropy in bits per character.
    private static func entropy(_ word: String) -> Double {
        let counts = Dictionary(word.map { ($0, 1) }, uniquingKeysWith: +)
        let length = Double(word.count)
        return counts.values.reduce(0) { sum, count in
            let p = Double(count) / length
            return sum - p * log2(p)
        }
    }
}
