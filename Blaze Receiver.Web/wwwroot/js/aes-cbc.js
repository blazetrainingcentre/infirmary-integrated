// aes-cbc.js
// Blaze Receiver (Web)
//
// .NET's managed System.Security.Cryptography.Aes throws PlatformNotSupportedException
// under the browser-wasm runtime (confirmed live: "Cryptography_AlgorithmNotSupported,
// Aes") -- this SDK has no wasm-tools workload providing the native crypto shim that
// desktop/Android get for free. The browser's own Web Crypto API (SubtleCrypto) does
// support AES-CBC natively, so MirrorClientService calls this instead of
// II.Encryption.DecryptAES for the one decrypt step; the key/IV bytes it passes still
// come from II.Encryption.Key/IV, so the algorithm's secret stays defined in one place.

window.decryptAesCbc = async function decryptAesCbc(base64Cipher, keyBytes, ivBytes) {
    const cryptoKey = await crypto.subtle.importKey(
        "raw", new Uint8Array(keyBytes), { name: "AES-CBC" }, false, ["decrypt"]);

    const cipherBytes = Uint8Array.from(atob(base64Cipher), c => c.charCodeAt(0));

    const plainBuffer = await crypto.subtle.decrypt(
        { name: "AES-CBC", iv: new Uint8Array(ivBytes) }, cryptoKey, cipherBytes);

    return new TextDecoder("utf-8").decode(plainBuffer);
};

// Mirrors II.Encryption.EncryptAES, for BroadcasterWebService's posts -- same reasoning
// as decryptAesCbc above: System.Security.Cryptography.Aes is not available in this
// browser-wasm build, so the browser's own AES-CBC does the encrypting instead.
window.encryptAesCbc = async function encryptAesCbc(plainText, keyBytes, ivBytes) {
    const cryptoKey = await crypto.subtle.importKey(
        "raw", new Uint8Array(keyBytes), { name: "AES-CBC" }, false, ["encrypt"]);

    const plainBytes = new TextEncoder().encode(plainText);

    const cipherBuffer = await crypto.subtle.encrypt(
        { name: "AES-CBC", iv: new Uint8Array(ivBytes) }, cryptoKey, plainBytes);

    return btoa(String.fromCharCode(...new Uint8Array(cipherBuffer)));
};
