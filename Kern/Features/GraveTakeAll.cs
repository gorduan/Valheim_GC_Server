using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Kern;

/// <summary>
/// Verdopplung beim Einsammeln aus dem eigenen Grabstein (Gorduan, 07.11.2026: „mein Sterben und mein Grabstein haben gerade
/// Sachen geklont … es wurden ganze Inventar-Items verdoppelt“, Live-Server; Log Profil Default: zweimal „Grave should fit in
/// inventory, loot all“ ohne eigenes „wants to takeall“, das Grab gehörte also einem anderen Spiel, danach ein voller
/// Grabstein und ein voller Charakter).
///
/// Ursache in Valheim (Container.cs, 1.0.20): Passt das eigene Grab ins Inventar, nimmt TombStone.Interact alles über
/// Container.TakeAll. Dessen Besitzer antwortet in RPC_RequestTakeAll nur „ja“, ohne den Besitz abzugeben; der Fragende nimmt
/// ihn sich selbst (ClaimOwnership) und räumt um. Bis das beim alten Besitzer ankommt, hält der sich weiter für den Besitzer,
/// und schreibt er in dieser Zeit das Grab, kommt dessen alter, voller Stand zurück. Beim Öffnen dagegen (RPC_RequestOpen)
/// schickt der alte Besitzer erst seinen neuesten Stand, gibt den Besitz ab (SetOwner) und antwortet dann.
///
/// Abhilfe: Gehört das Grab gerade einem anderen Spiel, fragt das eigene wie beim Öffnen an (sicherer Besitzwechsel), wartet,
/// bis das Grab ihm gehört, und nimmt dann alles über Valheims eigene Antwort (RPC_TakeAllResponse), damit Fixier-Logik,
/// Vorrats- und Leinenleiste wie gewohnt greifen. Gehört das Grab schon dem eigenen Spiel, bleibt alles wie in Vanilla.
/// </summary>
[HarmonyPatch(typeof(TombStone), nameof(TombStone.Interact))]
internal static class GraveTakeAllPatch
{
	[HarmonyPriority(Priority.High)]
	private static bool Prefix(TombStone __instance, Humanoid character, bool hold, ref bool __result)
	{
		if (hold || character == null || character != Player.m_localPlayer)
		{
			return true;
		}
		Container? container = __instance.m_container;
		ZNetView? view = container != null ? container.m_nview : null;
		if (container == null || view == null || !view.IsValid() || container.GetInventory() == null || container.GetInventory().NrOfItems() == 0)
		{
			return true;
		}
		if (container.GetComponent<GraveTakeAllWait>() != null)
		{
			__result = true;
			return false; // läuft schon: kein zweites Einsammeln
		}
		if (view.IsOwner() || !__instance.IsOwner() || !__instance.EasyFitInInventory((Player)character))
		{
			return true; // eigenes Spiel besitzt es (sicher) oder Valheim öffnet ohnehin das Fenster (sicherer Weg)
		}
		container.gameObject.AddComponent<GraveTakeAllWait>().Begin(container);
		view.InvokeRPC("RPC_RequestOpen", Game.instance.GetPlayerProfile().GetPlayerID());
		__result = true;
		return false;
	}
}

/// <summary>Antwort auf unsere Öffnen-Anfrage: kein Fenster, sondern warten, bis uns das Grab gehört (GraveTakeAllWait).</summary>
[HarmonyPatch(typeof(Container), nameof(Container.RPC_OpenResponse))]
internal static class GraveOpenResponsePatch
{
	[HarmonyPriority(Priority.First)]
	private static bool Prefix(Container __instance, bool granted)
	{
		GraveTakeAllWait? wait = __instance.GetComponent<GraveTakeAllWait>();
		if (wait == null)
		{
			return true;
		}
		if (!granted)
		{
			Object.Destroy(wait);
			return true; // Valheim meldet „wird benutzt“
		}
		wait.Granted();
		return false;
	}
}

/// <summary>Wartet nach der Freigabe höchstens drei Sekunden auf den Besitz, lädt den Stand frisch und nimmt dann alles.</summary>
internal sealed class GraveTakeAllWait : MonoBehaviour
{
	private const float Timeout = 3f;

	private Container? container;
	private float since;
	private bool granted;

	internal void Begin(Container grave)
	{
		container = grave;
		since = Time.time;
	}

	internal void Granted()
	{
		granted = true;
		since = Time.time;
	}

	private void Update()
	{
		if (container == null || container.m_nview == null || !container.m_nview.IsValid() || Player.m_localPlayer == null)
		{
			Destroy(this);
			return;
		}
		if (!granted || !container.m_nview.IsOwner())
		{
			if (Time.time - since > Timeout)
			{
				KernPlugin.Log.LogInfo("Grabstein: Übergabe kam nicht an, nichts genommen (erneut benutzen).");
				Destroy(this);
			}
			return;
		}
		Destroy(this);
		container.Load(); // neuester Stand, den der alte Besitzer vor der Übergabe geschickt hat
		container.RPC_TakeAllResponse(0L, true); // Valheims eigenes „alles nehmen“, jetzt als Besitzer
		KernPlugin.Log.LogInfo("Grabstein: nach sicherer Übergabe eingesammelt (vorher gehörte er einem anderen Spiel).");
	}
}
