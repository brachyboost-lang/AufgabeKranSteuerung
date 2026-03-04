using RestSharp;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace AufgabeKranSteuerung
{
    internal class Program
    {
        static void Main(string[] args)
        {
            var client = new RestClient("https://localhost:7264");

            // Start background info printing
            var infoThread = new Thread(() => InfoLoop(client)) { IsBackground = true };
            infoThread.Start();

            // Try to grab container repeatedly
            while (true)
            {
                GrabContainer(client);
                Thread.Sleep(1000);
            }
        }

        static void InfoLoop(RestClient client)
        {
            while (true)
            {
                try
                {
                    var reqContainer = new RestRequest("/api/getContainerInfo", Method.Get);
                    var respContainer = client.Execute(reqContainer);
                    Console.WriteLine($"Container: {respContainer.Content}");

                    var reqPos = new RestRequest("/api/getPos", Method.Get);
                    var respPos = client.Execute(reqPos);
                    Console.WriteLine($"Kran: {respPos.Content}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("InfoLoop error: " + ex.Message);
                }

                Thread.Sleep(500);
            }
        }

        // Read axis state from server. Uses GetDouble fallback for numeric types.
        static (int X, int Y, int Z, bool Grab) ReadAxis(RestClient client)
        {
            var req = new RestRequest("/api/getAxis", Method.Get);
            var resp = client.Execute(req);
            if (string.IsNullOrWhiteSpace(resp.Content)) throw new InvalidOperationException("Empty /api/getAxis response");

            using var doc = JsonDocument.Parse(resp.Content);
            var root = doc.RootElement;

            int GetIntOrRound(string name)
            {
                if (root.TryGetProperty(name, out var v))
                {
                    if (v.ValueKind == JsonValueKind.Number)
                    {
                        if (v.TryGetInt32(out var iv)) return iv;
                        return (int)Math.Round(v.GetDouble());
                    }
                }
                throw new InvalidOperationException($"Missing or invalid '{name}' in axis response");
            }

            bool GetBool(string name)
            {
                if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True) return true;
                if (root.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.False) return false;
                return false;
            }

            return (GetIntOrRound("X"), GetIntOrRound("Y"), GetIntOrRound("Z"), GetBool("Grab"));
        }

        static (int X, int Y, int Z) ReadContainer(RestClient client)
        {
            var req = new RestRequest("/api/getContainerInfo", Method.Get);
            var resp = client.Execute(req);
            if (string.IsNullOrWhiteSpace(resp.Content)) throw new InvalidOperationException("Empty /api/getContainerInfo response");

            using var doc = JsonDocument.Parse(resp.Content);
            var root = doc.RootElement;

            double GetDoubleOrThrow(string name)
            {
                if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number)
                    return v.GetDouble();
                throw new InvalidOperationException($"Missing or invalid '{name}' in container response");
            }

            return ((int)Math.Round(GetDoubleOrThrow("X")), (int)Math.Round(GetDoubleOrThrow("Y")), (int)Math.Round(GetDoubleOrThrow("Z")));
        }

        public static void GrabContainer(RestClient client)
        {
            try
            {
                // Read initial states from server
                var axis = ReadAxis(client);
                var container = ReadContainer(client);

                int x = axis.X;
                int y = axis.Y;
                int z = axis.Z;
                bool grab = axis.Grab;

                int containerX = container.X;
                int containerY = container.Y;
                int containerZ = container.Z;

                Console.WriteLine($"Start move: Crane({x},{y},{z}) -> Container({containerX},{containerY},{containerZ})");

                // Move step-by-step and use server as source-of-truth after each command
                while (x != containerX || y != containerY || z != containerZ)
                {
                    if (x < containerX) x++;
                    else if (x > containerX) x--;
                    if (y < containerY) y++;
                    else if (y > containerY) y--;
                    if (z < containerZ) z++;
                    else if (z > containerZ) z--;

                    var body = new { X = x, Y = y, Z = z, Grab = grab };
                    var move = new RestRequest("/api/control", Method.Post);
                    move.AddStringBody(JsonSerializer.Serialize(body), "application/json");
                    var postMove = client.Execute(move);

                    Console.WriteLine($"Sent move -> {x},{y},{z}  status: {postMove.StatusCode} respStatus: {postMove.ResponseStatus}");
                    if (!postMove.IsSuccessful)
                    {
                        Console.WriteLine("Control request failed: " + postMove.ErrorMessage);
                        // don't bail out immediately; try to read server state and continue
                    }

                    // Read authoritative axis from server and update local state
                    try
                    {
                        axis = ReadAxis(client);
                        x = axis.X; y = axis.Y; z = axis.Z; grab = axis.Grab;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Failed to read axis after move: " + ex.Message);
                    }

                    Thread.Sleep(200);
                }

                // Once positions match, send grab=true as a separate command
                if (!grab)
                {
                    var grabBody = new { X = x, Y = y, Z = z, Grab = true };
                    var grabReq = new RestRequest("/api/control", Method.Post);
                    grabReq.AddStringBody(JsonSerializer.Serialize(grabBody), "application/json");
                    var grabResp = client.Execute(grabReq);
                    Console.WriteLine($"Sent grab -> status: {grabResp.StatusCode} respStatus: {grabResp.ResponseStatus}");
                }

                Console.WriteLine("GrabContainer finished.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in GrabContainer: {ex.Message}");
            }
        }
    }
}