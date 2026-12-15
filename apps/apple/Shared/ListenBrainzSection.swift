import SwiftUI

/// Settings section for connecting ListenBrainz with a pasted user token.
/// Shared by the iOS List and the macOS grouped Form.
struct ListenBrainzSection: View {
    let connection: ListenBrainzConnection
    @State private var token = ""

    var body: some View {
        Section {
            if let username = connection.username {
                Label {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(username)
                        Text("Connected to ListenBrainz")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                    }
                } icon: {
                    Image(systemName: "person.crop.circle")
                }
                .accessibilityElement(children: .combine)
                Button("Disconnect", role: .destructive) {
                    connection.disconnect()
                }
            } else {
                Link(destination: ListenBrainzConnection.tokenPageURL) {
                    Label("Get your token", systemImage: "arrow.up.right.square")
                }
                SecureField("User token", text: $token)
                    .textContentType(.password)
                    #if os(iOS)
                    .textInputAutocapitalization(.never)
                    #endif
                    .autocorrectionDisabled()
                    .onSubmit(connect)
                HStack {
                    Button("Connect", action: connect)
                        .disabled(isBlank || connection.isConnecting)
                    if connection.isConnecting {
                        ProgressView()
                            .controlSize(.small)
                    }
                }
                if let error = connection.connectError {
                    Text(message(for: error))
                        .font(.footnote)
                        .foregroundStyle(.red)
                }
            }
        } header: {
            Text("ListenBrainz").textCase(nil)
        } footer: {
            if !connection.isConnected {
                Text("Also send your plays to ListenBrainz, an open, non-profit listening history. Listens on ListenBrainz are public.")
            }
        }
    }

    private var isBlank: Bool {
        token.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private func connect() {
        guard !isBlank else { return }
        Task {
            await connection.connect(token: token)
            if connection.isConnected { token = "" }
        }
    }

    private func message(for error: ListenBrainzConnection.ConnectError) -> LocalizedStringKey {
        switch error {
        case .invalidToken: "That token was not accepted."
        case .unreachable: "Could not reach ListenBrainz."
        }
    }
}
